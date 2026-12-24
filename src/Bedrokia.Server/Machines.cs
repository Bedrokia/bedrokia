// ┌───────────────────────────────────────────────────────────────────┐
// │  ____  _____ ____  ____   ___  _  __ ___    _                     │
// │ | __ )| ____|  _ \|  _ \ / _ \| |/ /|_ _|  / \                    │
// │ |  _ \|  _| | | | | |_) | | | | ' /  | |  / _ \                   │
// │ | |_) | |___| |_| |  _ <| |_| | . \  | | / ___ \                  │
// │ |____/|_____|____/|_| \_\\___/|_|\_\|___/_/   \_\                 │
// │                                                                   │
// │  Bedrokia - Minecraft: Bedrock Edition server software            │
// │  Licensed under the Apache License 2.0 - see LICENSE              │
// └───────────────────────────────────────────────────────────────────┘

using Bedrokia.Protocol;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>
/// Blocks with a job of their own, the world's side: beacons, campfires, conduits, composters, jukeboxes, crafters... and
/// what hoppers and comparators do with them. Rules and block entity data from Dragonfly (MIT) block/*.go, the rest from
/// the Minecraft wiki. What players do with them is in BedrockConnection.Machines.cs.
/// </summary>
public sealed partial class BedrokiaServer
{
    private const int CampfireStep = 10;

    // --- Shared ---

    /// <summary>The block entity at (x, y, z), made now for a block placed before it had one.</summary>
    internal static BlockEntity? MachineAt(World world, int x, int y, int z)
    {
        if (world.GetBlockEntity(x, y, z) is { } known)
            return known;
        if (world.GetBlock(x, y, z) is not { } block || BlockEntity.For(block) is not { } made)
            return null;
        world.SetBlockEntity(x, y, z, made);
        return made;
    }

    /// <summary>The data of a block entity changed: saved, shown to the players, read again by the comparators.</summary>
    internal void MachineChanged(World world, int x, int y, int z, BlockEntity entity)
    {
        world.SetBlockEntity(x, y, z, entity);
        if (!entity.Hidden)
            BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
        world.Redstone?.ContainerChanged(x, y, z);
    }

    /// <summary>A block whose states tell what it holds changes: the comparators behind a block see it too.</summary>
    internal void SetMachine(World world, int x, int y, int z, BlockType block)
    {
        SetBlockAndUpdate(x, y, z, block, world);
        world.Redstone?.ContainerChanged(x, y, z);
    }

    private void SoundAt(World world, int x, int y, int z, string name, float volume = 1, float pitch = 1) =>
        PlaySound(name, x + 0.5, y + 0.5, z + 0.5, world, volume, pitch);

    private static int State(BlockType? block, string key) => Convert.ToInt32(block?.States.GetValueOrDefault(key) ?? 0);

    // The items a block entity keeps in its data.
    private static readonly string[] HeldKeys = ["Item", "Item1", "Item2", "Item3", "Item4", "item", "RecordItem", "book"];

    /// <summary>A block went away with its block entity: what its data held falls (its container slots are spilled by who broke it).</summary>
    internal void SpillMachine(World world, int x, int y, int z, BlockEntity entity)
    {
        if (entity.Id is not ("ItemFrame" or "GlowItemFrame" or "Campfire" or "DecoratedPot" or "Jukebox" or "Lectern"))
            return;
        foreach (var key in HeldKeys)
            if (ItemNbt.Read(entity.Data.GetValueOrDefault(key)) is { } item)
            {
                entity.Data.Remove(key);
                DropItem(item, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
            }
        if (entity.Id == "Jukebox")
            StopRecord(world, x, y, z);
    }

    internal void TickMachines()
    {
        if (CurrentTick % CampfireStep != 0)
            return;
        foreach (var world in Worlds)
            foreach (var chunk in world.MachineChunks())
                foreach (var packed in chunk.Machines.ToArray())
                {
                    var (lx, y, lz) = BlockPos.Unpack(packed);
                    int x = (chunk.X << 4) + lx, z = (chunk.Z << 4) + lz;
                    if (world.GetBlockEntity(x, y, z) is not { } entity)
                        continue;
                    if (entity.Id == "Campfire")
                        TickCampfire(world, x, y, z, entity);
                    else if (entity.Id == "Conduit" && CurrentTick % 40 == 0)
                        TickConduit(world, x, y, z, entity);
                    else if (entity.Id == "Beacon" && CurrentTick % 80 == 0)
                        TickBeacon(world, x, y, z, entity);
                }
    }

    // --- Beacon (Dragonfly block/beacon.go) ---

    internal static int PyramidLevel(World world, int x, int y, int z)
    {
        for (var level = 0; level < 4; level++)
            for (var dx = -level - 1; dx <= level + 1; dx++)
            for (var dz = -level - 1; dz <= level + 1; dz++)
                if (world.GetBlock(x + dx, y - level - 1, z + dz)?.Name is not ("minecraft:iron_block" or "minecraft:gold_block"
                    or "minecraft:emerald_block" or "minecraft:diamond_block" or "minecraft:netherite_block"))
                    return level;
        return 4;
    }

    internal void TickBeacon(World world, int x, int y, int z, BlockEntity beacon)
    {
        var level = PyramidLevel(world, x, y, z);
        for (var above = y + 1; level > 0 && above <= Chunk.MaxY; above++)
            if (world.GetBlock(x, above, z) is { IsAir: false } block && block.Name != "minecraft:bedrock" && Redstone.Conducts(block))
                level = 0; // its beam is cut
        var before = Convert.ToInt32(beacon.Data.GetValueOrDefault("Levels", 0));
        if (level != before)
        {
            beacon.Data["Levels"] = level;
            MachineChanged(world, x, y, z, beacon);
            if (level == 0 || before == 0)
                SoundAt(world, x, y, z, level > 0 ? "beacon.activate" : "beacon.deactivate");
        }
        if (level == 0)
            return;
        SoundAt(world, x, y, z, "beacon.ambient");
        int primary = Convert.ToInt32(beacon.Data.GetValueOrDefault("Primary", 0)), secondary = Convert.ToInt32(beacon.Data.GetValueOrDefault("Secondary", 0));
        if (primary == 0 || !BeaconEffectAt(level, primary))
            return;
        var range = 10 + level * 10;
        var ticks = (9 + level * 2 - (level == 4 ? 1 : 0)) * TicksPerSecond;
        foreach (var player in _players)
        {
            if (!player.IsInGame || player.World != world || Math.Abs(player.Position.X - x - 0.5) > range || Math.Abs(player.Position.Z - z - 0.5) > range)
                continue;
            player.AddEffect(new EffectInstance((EffectType)primary, level == 4 && secondary == primary ? 1 : 0, ticks, true, true), EffectChangeCause.Beacon);
            if (level == 4 && secondary == (int)EffectType.Regeneration)
                player.AddEffect(new EffectInstance(EffectType.Regeneration, 0, ticks, true, true), EffectChangeCause.Beacon);
        }
    }

    private static bool BeaconEffectAt(int level, int effect) => (EffectType)effect switch
    {
        EffectType.Speed or EffectType.Haste => level >= 1,
        EffectType.Resistance or EffectType.JumpBoost => level >= 2,
        EffectType.Strength => level >= 3,
        _ => false,
    };

    /// <summary>Whether the beacon at (x, y, z) can give these two effects (0: none).</summary>
    internal bool BeaconAllows(World world, int x, int y, int z, int primary, int secondary) =>
        world.GetBlock(x, y, z)?.Name == "minecraft:beacon" && PyramidLevel(world, x, y, z) is var level && BeaconEffectAt(level, primary)
        && (secondary <= 0 || level == 4 && (secondary == primary || secondary == (int)EffectType.Regeneration));

    internal void SetBeacon(World world, int x, int y, int z, int primary, int secondary)
    {
        if (MachineAt(world, x, y, z) is not { Id: "Beacon" } beacon)
            return;
        beacon.Data["Primary"] = primary;
        beacon.Data["Secondary"] = Math.Max(0, secondary);
        MachineChanged(world, x, y, z, beacon);
        SoundAt(world, x, y, z, "beacon.power");
        TickBeacon(world, x, y, z, beacon);
    }

    // --- Campfires (Dragonfly block/campfire.go) ---

    internal const int CampfireCookTicks = 600;

    internal void TickCampfire(World world, int x, int y, int z, BlockEntity fire)
    {
        if (world.GetBlock(x, y, z) is not { } block || State(block, "extinguished") != 0)
            return;
        if (world.IsWaterlogged(x, y, z) || world.GetBlock(x, y + 1, z)?.Name is "minecraft:water" or "minecraft:flowing_water")
        {
            LightCampfire(world, x, y, z, block, false);
            return;
        }
        if (_blockRandom.NextDouble() < 0.016 * CampfireStep)
            SoundAt(world, x, y, z, "block.campfire.crackle");
        var shown = false;
        for (var i = 1; i <= 4; i++)
        {
            if (ItemNbt.Read(fire.Data.GetValueOrDefault("Item" + i)) is not { } food)
                continue;
            world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
            var left = Convert.ToInt32(fire.Data.GetValueOrDefault("ItemTime" + i, 0)) - CampfireStep;
            fire.Data["ItemTime" + i] = left;
            if (left > 0)
                continue;
            fire.Data.Remove("Item" + i);
            fire.Data.Remove("ItemTime" + i);
            shown = true;
            if ((Smelting.Result("Smoker", food) is { } cooked ? ItemStack.Of(cooked) : food) is { } product)
                DropItem(product, x + 0.5f, y + 0.6f, z + 0.5f, world: world);
        }
        if (shown)
            MachineChanged(world, x, y, z, fire);
        if (CurrentTick % (CampfireStep * 2) != 0)
            return;
        var damage = block.Name == "minecraft:soul_campfire" ? 2 : 1;
        foreach (var player in _players.ToList())
            if (player.IsInGame && !player.Dead && player.World == world && (int)Math.Floor(player.Position.X) == x && (int)Math.Floor(player.Position.Z) == z
                && player.Position.Y - BedrockConnection.EyeHeight - y is > -0.5f and < 0.6f)
                player.HurtByCampfire(damage, x, z);
        foreach (var mob in Mobs.All.ToList())
            if (mob.World == world && !mob.Dead && (int)Math.Floor(mob.X) == x && (int)Math.Floor(mob.Z) == z && mob.Y - y is > -0.5 and < 0.6)
                Mobs.Damage(mob, damage, null, source: DamageSource.Custom("campfire"));
    }

    /// <summary>Lights a campfire or puts it out (what cooks on it starts again).</summary>
    internal void LightCampfire(World world, int x, int y, int z, BlockType block, bool lit)
    {
        SetMachine(world, x, y, z, BedrockConnection.With(block, "extinguished", (byte)(lit ? 0 : 1)));
        SoundAt(world, x, y, z, lit ? "fire.ignite" : "random.fizz");
        if (lit || MachineAt(world, x, y, z) is not { } fire)
            return;
        for (var i = 1; i <= 4; i++)
            if (fire.Data.ContainsKey("Item" + i))
                fire.Data["ItemTime" + i] = CampfireCookTicks;
        MachineChanged(world, x, y, z, fire);
    }

    /// <summary>Flint and steel or a fire charge on something that can burn quietly: campfire, candle, candle cake. False: nothing to light.</summary>
    internal bool Light(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { } block || world.IsWaterlogged(x, y, z))
            return false;
        if (block.Name.EndsWith("campfire") && State(block, "extinguished") != 0)
        {
            LightCampfire(world, x, y, z, block, true);
            return true;
        }
        if (!block.Name.Contains("candle") || !block.States.ContainsKey("lit") || State(block, "lit") != 0)
            return false;
        SetMachine(world, x, y, z, BedrockConnection.With(block, "lit", (byte)1));
        SoundAt(world, x, y, z, "fire.ignite");
        return true;
    }

    // --- Conduit (Minecraft wiki) ---

    private static bool IsWater(World world, int x, int y, int z) =>
        world.GetBlock(x, y, z)?.Name is "minecraft:water" or "minecraft:flowing_water" || world.IsWaterlogged(x, y, z);

    /// <summary>Frame blocks around a conduit (42 at most), 0 when it is not in water.</summary>
    internal static int ConduitFrame(World world, int x, int y, int z)
    {
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
        for (var dz = -1; dz <= 1; dz++)
            if ((dx, dy, dz) != (0, 0, 0) && !IsWater(world, x + dx, y + dy, z + dz))
                return 0;
        var frame = 0;
        for (var dx = -2; dx <= 2; dx++)
        for (var dy = -2; dy <= 2; dy++)
        for (var dz = -2; dz <= 2; dz++)
            // Three rings: in the plane of each axis, two blocks away.
            if ((dx == 0 || dy == 0 || dz == 0) && Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) == 2
                && world.GetBlock(x + dx, y + dy, z + dz)?.Name is "minecraft:prismarine" or "minecraft:dark_prismarine" or "minecraft:prismarine_bricks" or "minecraft:sea_lantern")
                frame++;
        return frame;
    }

    internal void TickConduit(World world, int x, int y, int z, BlockEntity conduit)
    {
        var frame = ConduitFrame(world, x, y, z);
        var active = frame >= 16;
        if (active != (conduit.CookTicks == 1)) // kept in the entity: on or off
        {
            conduit.CookTicks = active ? 1 : 0;
            SoundAt(world, x, y, z, active ? "conduit.activate" : "conduit.deactivate");
        }
        if (!active)
            return;
        SoundAt(world, x, y, z, "conduit.ambient");
        var range = frame / 7 * 16;
        foreach (var player in _players)
        {
            var (px, py, pz) = player.Position;
            if (player.IsInGame && player.World == world && Near(px, py, pz, range) && IsWater(world, (int)Math.Floor(px), (int)Math.Floor(py - 1), (int)Math.Floor(pz)))
                player.AddEffect(new EffectInstance(EffectType.ConduitPower, 0, 260, true, true), EffectChangeCause.Beacon);
        }
        if (frame < 42)
            return;
        var prey = Mobs.All.FirstOrDefault(m => m.World == world && !m.Dead && m.Kind.Hostile && Near(m.X, m.Y, m.Z, 8)
                                                && IsWater(world, (int)Math.Floor(m.X), (int)Math.Floor(m.Y + 0.1), (int)Math.Floor(m.Z)));
        if (prey is null)
            return;
        Mobs.Damage(prey, 4, null, source: DamageSource.Custom("conduit"));
        SoundAt(world, x, y, z, "conduit.attack");

        bool Near(double ex, double ey, double ez, double r) => Math.Pow(ex - x - 0.5, 2) + Math.Pow(ey - y - 0.5, 2) + Math.Pow(ez - z - 0.5, 2) <= r * r;
    }

    // --- Composter (chances of the Minecraft wiki) ---

    internal static double CompostChance(string item)
    {
        var name = item.StartsWith("minecraft:") ? item["minecraft:".Length..] : "";
        switch (name)
        {
            case "cake" or "pumpkin_pie":
                return 1;
            case "baked_potato" or "bread" or "cookie" or "flowering_azalea" or "hay_block" or "brown_mushroom_block" or "red_mushroom_block"
                or "nether_wart_block" or "warped_wart_block" or "pitcher_plant" or "torchflower":
                return 0.85;
            case "apple" or "azalea" or "beetroot" or "big_dripleaf" or "brown_mushroom" or "red_mushroom" or "carrot" or "carved_pumpkin" or "cocoa_beans"
                or "crimson_roots" or "warped_roots" or "fern" or "large_fern" or "waterlily" or "melon_block" or "moss_block" or "pale_moss_block" or "mushroom_stem"
                or "crimson_fungus" or "warped_fungus" or "nether_wart" or "potato" or "pumpkin" or "sea_pickle" or "shelf_mushroom" or "shroomlight" or "spore_blossom"
                or "straw_bed" or "wheat" or "wither_rose" or "dandelion" or "poppy" or "blue_orchid" or "allium" or "azure_bluet" or "red_tulip" or "orange_tulip"
                or "white_tulip" or "pink_tulip" or "oxeye_daisy" or "cornflower" or "lily_of_the_valley" or "sunflower" or "lilac" or "rose_bush" or "peony"
                or "open_eyeblossom" or "closed_eyeblossom" or "golden_dandelion":
                return 0.65;
            case "cactus" or "dried_kelp_block" or "azalea_leaves_flowered" or "glow_lichen" or "melon_slice" or "nether_sprouts" or "sugar_cane" or "tall_grass"
                or "twisting_vines" or "weeping_vines" or "vine":
                return 0.5;
            case "beetroot_seeds" or "bush" or "cactus_flower" or "dried_kelp" or "firefly_bush" or "glow_berries" or "grass_block" or "hanging_roots" or "kelp" or "leaf_litter"
                or "mangrove_propagule" or "mangrove_roots" or "melon_seeds" or "moss_carpet" or "pale_hanging_moss" or "pale_moss_carpet" or "pink_petals" or "pitcher_pod"
                or "pumpkin_seeds" or "red_shrub" or "seagrass" or "short_grass" or "short_dry_grass" or "small_dripleaf_block" or "sweet_berries" or "tall_dry_grass"
                or "torchflower_seeds" or "wheat_seeds" or "wildflowers":
                return 0.3;
        }
        return name.EndsWith("_sapling") || name.EndsWith("_leaves") || name == "azalea_leaves" ? 0.3 : 0;
    }

    /// <summary>One item goes in the composter; false when it takes none now.</summary>
    internal bool Compost(World world, int x, int y, int z, ItemStack item)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:composter" } block || State(block, "composter_fill_level") is var level && level >= 7
            || CompostChance(item.Type.Name) is var chance && chance <= 0)
            return false;
        var raised = level == 0 || _blockRandom.NextDouble() < chance; // the first layer always fills
        SoundAt(world, x, y, z, raised ? "block.composter.fill_success" : "block.composter.fill");
        BroadcastIn(world, Packets.LevelEvent(2005, x, y, z, 0));
        if (!raised)
            return true;
        SetMachine(world, x, y, z, BedrockConnection.With(block, "composter_fill_level", level + 1));
        if (level + 1 == 7)
            FinishCompost(world, x, y, z);
        return true;
    }

    internal void FinishCompost(World world, int x, int y, int z) => Schedule(20, () =>
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:composter" } full || State(full, "composter_fill_level") != 7)
            return;
        SetMachine(world, x, y, z, BedrockConnection.With(full, "composter_fill_level", 8));
        SoundAt(world, x, y, z, "block.composter.ready");
    });

    internal ItemStack? EmptyComposter(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:composter" } block || State(block, "composter_fill_level") != 8)
            return null;
        SetMachine(world, x, y, z, BedrockConnection.With(block, "composter_fill_level", 0));
        SoundAt(world, x, y, z, "block.composter.empty");
        return ItemStack.Of("bone_meal");
    }

    // --- Jukebox ---

    // Author, title, length in seconds and comparator level of each record (Minecraft wiki).
    private static readonly Dictionary<string, (string Title, int Seconds, int Level)> Records = new()
    {
        ["13"] = ("C418 - 13", 178, 1), ["cat"] = ("C418 - cat", 185, 2), ["blocks"] = ("C418 - blocks", 345, 3), ["chirp"] = ("C418 - chirp", 185, 4),
        ["far"] = ("C418 - far", 174, 5), ["mall"] = ("C418 - mall", 197, 6), ["mellohi"] = ("C418 - mellohi", 96, 7), ["stal"] = ("C418 - stal", 150, 8),
        ["strad"] = ("C418 - strad", 188, 9), ["ward"] = ("C418 - ward", 251, 10), ["11"] = ("C418 - 11", 71, 11), ["wait"] = ("C418 - wait", 237, 12),
        ["pigstep"] = ("Lena Raine - Pigstep", 148, 13), ["otherside"] = ("Lena Raine - otherside", 195, 14), ["5"] = ("Samuel Åberg - 5", 178, 15),
        ["relic"] = ("Aaron Cherof - Relic", 219, 14), ["creator"] = ("Lena Raine - Creator", 176, 12),
        ["creator_music_box"] = ("Lena Raine - Creator (Music Box)", 73, 11), ["precipice"] = ("Aaron Cherof - Precipice", 299, 13),
        ["tears"] = ("Amos Roddy - Tears", 175, 10), ["lava_chicken"] = ("Hyper Potions - Lava Chicken", 135, 9),
        ["flurry"] = ("Hyper Potions - Flurry", 155, 7), ["bounce"] = ("fingerspit - Bounce", 234, 8),
    };

    private const string DiscPrefix = "minecraft:music_disc_";

    // When the record of a jukebox ends. ponytail: a restart stops the music, the disc stays in.
    private readonly Dictionary<(World, int, int, int), long> _playing = [];

    private static (string Name, (string Title, int Seconds, int Level) Info)? RecordOf(ItemStack? item) =>
        item?.Type.Name.StartsWith(DiscPrefix) == true && Records.TryGetValue(item.Type.Name[DiscPrefix.Length..], out var info) ? (item.Type.Name[DiscPrefix.Length..], info) : null;

    /// <summary>Puts a record in an empty jukebox and plays it; false when it does not go in.</summary>
    internal bool InsertRecord(World world, int x, int y, int z, ItemStack disc)
    {
        if (RecordOf(disc) is not { } record || world.GetBlock(x, y, z)?.Name != "minecraft:jukebox" || MachineAt(world, x, y, z) is not { } box || box.Data.ContainsKey("RecordItem"))
            return false;
        box.Data["RecordItem"] = ItemNbt.Write(disc.Split(1));
        MachineChanged(world, x, y, z, box);
        BroadcastIn(world, BedrockConnection.LevelSound("record.null", x + 0.5f, y + 0.5f, z + 0.5f, -1));
        BroadcastIn(world, BedrockConnection.LevelSound("record." + record.Name, x + 0.5f, y + 0.5f, z + 0.5f, -1));
        foreach (var player in _players)
            if (player.IsInGame && player.World == world && Math.Abs(player.Position.X - x) < 64 && Math.Abs(player.Position.Z - z) < 64)
                player.SendPopup("Now playing: " + record.Info.Title);
        var end = CurrentTick + record.Info.Seconds * TicksPerSecond;
        _playing[(world, x, y, z)] = end;
        world.Redstone?.TrappedChestViewers(x, y, z, 15); // a jukebox gives power while it plays
        Schedule(record.Info.Seconds * TicksPerSecond, () =>
        {
            if (!_playing.TryGetValue((world, x, y, z), out var due) || due != end)
                return;
            var slot = _playlistSlots.GetValueOrDefault((world, x, y, z), -1);
            StopRecord(world, x, y, z);
            NextRecord(world, x, y, z, slot);
        });
        return true;
    }

    private void StopRecord(World world, int x, int y, int z)
    {
        _playlistSlots.Remove((world, x, y, z));
        if (!_playing.Remove((world, x, y, z)))
            return;
        BroadcastIn(world, BedrockConnection.LevelSound("record.null", x + 0.5f, y + 0.5f, z + 0.5f, -1));
        world.Redstone?.TrappedChestViewers(x, y, z, 0);
    }

    internal ItemStack? TakeRecord(World world, int x, int y, int z)
    {
        if (world.GetBlockEntity(x, y, z) is not { Id: "Jukebox" } box || ItemNbt.Read(box.Data.GetValueOrDefault("RecordItem")) is not { } disc)
            return null;
        var slot = _playlistSlots.GetValueOrDefault((world, x, y, z), -1);
        box.Data.Remove("RecordItem");
        StopRecord(world, x, y, z);
        MachineChanged(world, x, y, z, box);
        Schedule(1, () => NextRecord(world, x, y, z, slot));
        return disc;
    }

    // --- Decorated pot (Dragonfly block/decorated_pot.go) ---

    /// <summary>One item goes in the pot; false when it holds another kind or is full.</summary>
    internal bool InsertInPot(World world, int x, int y, int z, ItemStack stack)
    {
        if (world.GetBlock(x, y, z)?.Name != "minecraft:decorated_pot" || MachineAt(world, x, y, z) is not { } pot)
            return false;
        var inside = ItemNbt.Read(pot.Data.GetValueOrDefault("item"));
        if (inside is not null && (!inside.StacksWith(stack) || inside.Count >= inside.MaxCount))
            return false;
        var count = (inside?.Count ?? 0) + 1;
        pot.Data["item"] = ItemNbt.Write(stack.Split(count));
        SoundAt(world, x, y, z, "block.decorated_pot.insert", 1, 0.7f + 0.5f * count / stack.MaxCount);
        MachineChanged(world, x, y, z, pot);
        Wobble(world, x, y, z, 2);
        return true;
    }

    /// <summary>The pot shakes: 1 refused, 2 taken.</summary>
    internal void Wobble(World world, int x, int y, int z, byte animation)
    {
        if (MachineAt(world, x, y, z) is not { } pot)
            return;
        pot.Data["animation"] = animation;
        BroadcastIn(world, BlockEntity.DataPacket(x, y, z, pot));
        pot.Data.Remove("animation");
    }

    // --- Bell ---

    // ponytail: heard, not seen: no source says what the client reads to swing it.
    internal void RingBell(World world, int x, int y, int z) => SoundAt(world, x, y, z, "block.bell.hit", 2);

    /// <summary>A projectile landed in the block at (x, y, z): bells ring, pots break, flames light.</summary>
    internal void ProjectileOn(World world, int x, int y, int z, bool burning)
    {
        switch (world.GetBlock(x, y, z)?.Name)
        {
            case "minecraft:bell":
                RingBell(world, x, y, z);
                break;
            case "minecraft:decorated_pot":
                var sherds = PotSherds(world.GetBlockEntity(x, y, z));
                SetBlockAndUpdate(x, y, z, Blocks.Air, world);
                SoundAt(world, x, y, z, "shatter.decorated_pot");
                foreach (var name in sherds)
                    if (ItemStack.Of(name) is { } sherd)
                        DropItem(sherd, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
                break;
            default:
                if (burning)
                    Light(world, x, y, z);
                break;
        }
    }

    internal static string[] PotSherds(BlockEntity? pot) =>
        pot?.Data.GetValueOrDefault("sherds") is NbtList list ? [.. list.Values.OfType<string>()] : ["minecraft:brick", "minecraft:brick", "minecraft:brick", "minecraft:brick"];

    // --- Bookshelf ---

    /// <summary>The books a player or a hopper put in or took are seen on the shelf.</summary>
    internal void ShowBooks(World world, int x, int y, int z, BlockEntity shelf)
    {
        if (world.GetBlock(x, y, z) is not { } block)
            return;
        var stored = 0;
        for (var slot = 0; slot < 6; slot++)
            if (shelf.Items![slot] is not null)
                stored |= 1 << slot;
        var changed = stored ^ State(block, "books_stored");
        if (changed == 0)
            return;
        shelf.CookTicks = System.Numerics.BitOperations.Log2((uint)changed) + 1; // the slot last touched, for comparators
        SetMachine(world, x, y, z, BedrockConnection.With(block, "books_stored", stored));
    }

    // --- Hives ---

    /// <summary>Shears or a bottle on a full hive: what it gives, null when it is not full.</summary>
    internal ItemStack? Harvest(World world, int x, int y, int z, string tool)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:bee_nest" or "minecraft:beehive" } hive || State(hive, "honey_level") < 5)
            return null;
        SetMachine(world, x, y, z, BedrockConnection.With(hive, "honey_level", 0));
        SoundAt(world, x, y, z, tool == "shears" ? "block.beehive.shear" : "bucket.fill_water");
        return tool == "shears" ? ItemStack.Of("honeycomb", 3) : ItemStack.Of("honey_bottle");
    }

    // --- Respawn anchor ---

    internal bool ChargeAnchor(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:respawn_anchor" } anchor || State(anchor, "respawn_anchor_charge") is var charge && charge >= 4)
            return false;
        SetMachine(world, x, y, z, BedrockConnection.With(anchor, "respawn_anchor_charge", charge + 1));
        SoundAt(world, x, y, z, "respawn_anchor.charge");
        return true;
    }

    // --- Crafter ---

    private static int DisabledSlots(BlockEntity crafter) => Convert.ToInt32(crafter.Data.GetValueOrDefault("disabled_slots", 0));

    internal void ToggleCrafterSlot(World world, int x, int y, int z, int slot, bool disabled)
    {
        if (MachineAt(world, x, y, z) is not { Id: "Crafter" } crafter || slot is < 0 or > 8 || disabled && crafter.Items![slot] is not null)
            return;
        crafter.Data["disabled_slots"] = disabled ? DisabledSlots(crafter) | 1 << slot : DisabledSlots(crafter) & ~(1 << slot);
        SoundAt(world, x, y, z, disabled ? "crafter.disable_slot" : "random.click");
        MachineChanged(world, x, y, z, crafter);
    }

    // An item a player put in a disabled slot opens it: the client is not told which are disabled when it opens the window.
    internal static void EnableFilledSlots(BlockEntity crafter)
    {
        var disabled = DisabledSlots(crafter);
        for (var slot = 0; slot < 9 && disabled != 0; slot++)
            if (crafter.Items![slot] is not null)
                disabled &= ~(1 << slot);
        crafter.Data["disabled_slots"] = disabled;
    }

    // Where a hopper or dropper puts an item: the first empty slot, else the smallest pile of the same item.
    private static int? CrafterSlot(BlockEntity crafter, ItemStack item)
    {
        int? smallest = null;
        for (var slot = 0; slot < 9; slot++)
        {
            if (crafter.Items![slot] is not { } there)
            {
                if ((DisabledSlots(crafter) >> slot & 1) == 0)
                    return slot;
            }
            else if (there.StacksWith(item) && there.Count < there.MaxCount && (smallest is not { } best || there.Count < crafter.Items[best]!.Count))
                smallest = slot;
        }
        return smallest;
    }

    /// <summary>What the 3 x 3 grid makes (shape checked, mirrored or not), null when nothing.</summary>
    internal static IReadOnlyList<ItemStack>? CraftGrid(Inventory grid)
    {
        var filled = Enumerable.Range(0, 9).Where(i => grid[i] is not null).ToList();
        if (filled.Count == 0)
            return null;
        int left = filled.Min(i => i % 3), top = filled.Min(i => i / 3), width = filled.Max(i => i % 3) - left + 1, height = filled.Max(i => i / 3) - top + 1;
        foreach (var recipe in Recipes.All)
        {
            if (recipe.Block != "crafting_table" || recipe.Outputs.Count == 0)
                continue;
            if (recipe.Width > 0)
            {
                if (recipe.Width == width && recipe.Inputs.Count == width * height && (Fits(false) || Fits(true)))
                    return recipe.Outputs;
                continue;
            }
            var wanted = recipe.Inputs.Where(i => !i.Empty).ToList();
            if (wanted.Sum(i => Math.Max(1, i.Count)) != filled.Count)
                continue;
            var free = filled.ToList();
            if (wanted.All(input => Enumerable.Range(0, Math.Max(1, input.Count)).All(_ =>
                    free.FindIndex(i => input.Matches(grid[i]!)) is var at and >= 0 && RemoveAt(free, at))))
                return recipe.Outputs;

            bool Fits(bool mirrored)
            {
                for (var row = 0; row < height; row++)
                for (var column = 0; column < width; column++)
                {
                    var input = recipe.Inputs[row * width + (mirrored ? width - 1 - column : column)];
                    var has = grid[(top + row) * 3 + left + column];
                    if (has is null ? !input.Empty : input.Empty || input.Count > 1 || !input.Matches(has))
                        return false;
                }
                return true;
            }
        }
        return SpecialRecipes.Craft([.. filled.Select(i => grid[i]!)]) is { } special ? [special] : null;

        static bool RemoveAt(List<int> list, int at)
        {
            list.RemoveAt(at);
            return true;
        }
    }

    // A powered crafter makes one result, into the container in front of it or out in the world.
    private void RunCrafter(World world, int x, int y, int z, BlockType block, BlockEntity crafter)
    {
        var grid = crafter.Items!;
        if (CraftGrid(grid) is not { } made)
        {
            SoundAt(world, x, y, z, "crafter.fail");
            return;
        }
        var facing = ((string)block.States["orientation"]).Split('_')[0] switch { "down" => 0, "up" => 1, "north" => 2, "south" => 3, "west" => 4, _ => 5 };
        var (dx, dy, dz) = BedrockConnection.FaceOffset(facing);
        var outputs = made.Select(o => o.Split(o.Count)).ToList();
        if (Events.HasBlockDispense)
        {
            var ev = new BlockDispenseEvent(new BlockPos(x, y, z), outputs[0], new(dx, dy, dz));
            if (!Events.OnBlockDispense(ev))
                return;
            outputs[0] = ev.Item;
        }
        for (var slot = 0; slot < 9; slot++)
            if (grid[slot] is not null)
                TakeOne(grid, slot);
        foreach (var output in outputs)
        {
            var hand = new Inventory(1) { [0] = output };
            while (hand[0] is { } rest && MoveOne(world, hand, 0, rest, (x, y, z), (x + dx, y + dy, z + dz), fromAbove: facing == 0))
            {
            }
            if (hand[0] is { } left)
                DropItem(left, x + 0.5f + dx * 0.7f, y + 0.4f + dy * 0.7f, z + 0.5f + dz * 0.7f, (dx * 0.25f, dy * 0.25f + 0.1f, dz * 0.25f), world: world);
        }
        SoundAt(world, x, y, z, "crafter.craft");
        ContainerChanged(world, x, y, z);
    }

    // --- Hoppers ---

    // A hopper or dropper gives one item to a block that is no container.
    private bool InsertInMachine(World world, ItemStack one, (int X, int Y, int Z) from, (int X, int Y, int Z) to, bool fromAbove)
    {
        var name = world.GetBlock(to.X, to.Y, to.Z)?.Name;
        if (!(name == "minecraft:composter" && fromAbove || name is "minecraft:jukebox" or "minecraft:decorated_pot"))
            return false;
        if (Events.HasItemTransfer && (new ItemTransferEvent(new BlockPos(from.X, from.Y, from.Z), new BlockPos(to.X, to.Y, to.Z), one) is var ev)
            && (!Events.OnItemTransfer(ev) || ev.Item != one))
            return false;
        return name switch
        {
            "minecraft:composter" => Compost(world, to.X, to.Y, to.Z, one),
            "minecraft:jukebox" => InsertRecord(world, to.X, to.Y, to.Z, one),
            _ => InsertInPot(world, to.X, to.Y, to.Z, one),
        };
    }

    // A hopper takes from the block above it that is no container: bone meal, a record that ended, an item of a pot.
    private bool PullFromMachine(World world, int x, int y, int z, Inventory items)
    {
        var name = world.GetBlock(x, y, z)?.Name;
        var pot = name == "minecraft:decorated_pot" ? world.GetBlockEntity(x, y, z) : null;
        var one = name switch
        {
            "minecraft:composter" when State(world.GetBlock(x, y, z), "composter_fill_level") == 8 => ItemStack.Of("bone_meal"),
            "minecraft:jukebox" when !_playing.ContainsKey((world, x, y, z)) => ItemNbt.Read(world.GetBlockEntity(x, y, z)?.Data.GetValueOrDefault("RecordItem")),
            "minecraft:decorated_pot" => ItemNbt.Read(pot?.Data.GetValueOrDefault("item"))?.Split(1),
            _ => null,
        };
        if (one is null || Events.HasItemTransfer && !Events.OnItemTransfer(new ItemTransferEvent(new BlockPos(x, y, z), new BlockPos(x, y - 1, z), one)))
            return false;
        if (items.Add(one).Changed.Count == 0)
            return false;
        if (name == "minecraft:composter")
            EmptyComposter(world, x, y, z);
        else if (name == "minecraft:jukebox")
            TakeRecord(world, x, y, z);
        else
        {
            var inside = ItemNbt.Read(pot!.Data["item"])!;
            if (inside.Count > 1)
                pot.Data["item"] = ItemNbt.Write(inside.Split(inside.Count - 1));
            else
                pot.Data.Remove("item");
            MachineChanged(world, x, y, z, pot);
        }
        ContainerChanged(world, x, y - 1, z);
        return true;
    }

    // --- Comparators (levels of the Minecraft wiki) ---

    /// <summary>What a comparator reads from a block that is no plain container, null for the others.</summary>
    internal static int? MachineLevel(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { } block)
            return null;
        var entity = world.GetBlockEntity(x, y, z);
        switch (block.Name)
        {
            case "minecraft:frame" or "minecraft:glow_frame":
                return entity?.Data.ContainsKey("Item") == true ? 1 + Convert.ToInt32(entity.Data.GetValueOrDefault("ItemRotation", (byte)0)) : 0;
            case "minecraft:composter":
                return State(block, "composter_fill_level");
            case "minecraft:cake":
                return (7 - State(block, "bite_counter")) * 2;
            case "minecraft:cauldron":
                return State(block, "fill_level") is var fill && fill > 0 && block.States["cauldron_liquid"] is "lava" ? 3 : (fill + 1) / 2;
            case "minecraft:respawn_anchor":
                return Math.Max(0, State(block, "respawn_anchor_charge") * 4 - 1);
            case "minecraft:bee_nest" or "minecraft:beehive":
                return State(block, "honey_level");
            case "minecraft:jukebox":
                return RecordOf(ItemNbt.Read(entity?.Data.GetValueOrDefault("RecordItem")))?.Info.Level ?? 0;
            case "minecraft:lectern":
                if (entity?.Data.ContainsKey("book") != true)
                    return 0;
                int pages = Convert.ToInt32(entity.Data.GetValueOrDefault("totalPages", 0)), page = Convert.ToInt32(entity.Data.GetValueOrDefault("page", 0));
                return pages <= 1 ? 15 : 1 + page * 14 / (pages - 1);
            case "minecraft:decorated_pot":
                return ItemNbt.Read(entity?.Data.GetValueOrDefault("item")) is { } item ? 1 + item.Count * 14 / item.MaxCount : 0;
            case "minecraft:chiseled_bookshelf":
                return entity?.CookTicks ?? 0;
            case "minecraft:crafter":
                return entity?.Items is { } grid ? Enumerable.Range(0, 9).Count(slot => grid[slot] is not null || (DisabledSlots(entity) >> slot & 1) != 0) : 0;
        }
        if (entity is { Id: "Shelf", Items: { } shown }) // each place its own bit
            return Enumerable.Range(0, 3).Sum(slot => shown[slot] is null ? 0 : 1 << slot);
        return block.Name.EndsWith("candle_cake") ? 14 : null;
    }

    // --- Dispensers: the items that act on what is in front (Minecraft wiki, Bedrock Edition) ---

    // Null: nothing special here (see UseFromDispenser).
    private (bool Used, ItemStack? Back)? UseOnMachine(World world, string name, ItemStack item, (int X, int Y, int Z) front, int facing, BlockPos at, System.Numerics.Vector3 velocity)
    {
        var (x, y, z) = front;
        var there = world.GetBlock(x, y, z);
        (bool, ItemStack?) used = (true, null), refused = (false, null);
        (bool, ItemStack?) Worn() => (true, item.Damage + 1 >= item.MaxDurability ? null : item.WithDamage(item.Damage + 1));
        switch (name)
        {
            case "firework_rocket":
                LaunchFirework(x + 0.5, y + 0.2, z + 0.5, item, world);
                return used;
            case "wind_charge":
                Projectiles.Spawn(ProjectileManager.WindCharge, world, new(at.X + 0.5f + (x - at.X) * 0.8f, at.Y + 0.5f + (y - at.Y) * 0.8f, at.Z + 0.5f + (z - at.Z) * 0.8f), velocity * 1.1f, potion: 0, damage: 1, pickup: false);
                BroadcastIn(world, Packets.LevelEvent(1002, at.X, at.Y, at.Z, 0));
                return used;
            case "flint_and_steel" when Light(world, x, y, z):
                return Worn();
            case "glowstone" when there?.Name == "minecraft:respawn_anchor":
                return ChargeAnchor(world, x, y, z) ? used : refused;
            case "shears":
                if (Harvest(world, x, y, z, "shears") is { } comb)
                {
                    DropItem(comb, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
                    return Worn();
                }
                return Mobs.All.FirstOrDefault(m => m.World == world && !m.Dead && (int)Math.Floor(m.X) == x && (int)Math.Floor(m.Z) == z && Math.Abs(m.Y - y) < 1 && Mobs.ShearSheep(m)) is null
                    ? refused : Worn();
            case "glass_bottle":
                if (Harvest(world, x, y, z, "glass_bottle") is { } honey)
                    return (true, honey);
                return IsWater(world, x, y, z) ? (true, ItemStack.Of("potion")) : null;
            case "honeycomb" when there is not null && Waxed(there) is { } waxed:
                SetBlockAndUpdate(x, y, z, waxed, world);
                SoundAt(world, x, y, z, "copper.wax.on");
                return used;
            case "potion" when item.Meta == 0 && there?.Name is "minecraft:dirt" or "minecraft:coarse_dirt" or "minecraft:dirt_with_roots" && Blocks.ByName("mud") is { } mud:
                SetBlockAndUpdate(x, y, z, mud, world);
                return (true, ItemStack.Of("glass_bottle"));
            case "bucket" when there?.Name == "minecraft:powder_snow":
                SetBlockAndUpdate(x, y, z, Blocks.Air, world);
                return (true, ItemStack.Of("powder_snow_bucket"));
            case "powder_snow_bucket":
                if (there is not { IsAir: true })
                    return refused;
                SetBlockAndUpdate(x, y, z, Blocks.ByName("powder_snow")!, world);
                return (true, ItemStack.Of("bucket"));
            case "armor_stand":
                if (there is null || BlockPhysics.IsSolid(there))
                    return refused;
                Decorations.Place(world, x + 0.5, y, z + 0.5, facing switch { 2 => 180, 4 => 90, 5 => 270, _ => 0 });
                return used;
        }
        if (BedrockConnection.FishInBucket(name) is { } fish)
        {
            if (there is null || !there.IsAir && !Fluids.IsLiquid(there))
                return refused;
            if (world.Dimension != 1)
                SetBlockAndUpdate(x, y, z, Fluids.Source("water"), world);
            Mobs.Spawn(fish, x + 0.5, y, z + 0.5, world);
            return (true, ItemStack.Of("bucket"));
        }
        if (VehicleManager.ForItem(name) is { } vehicle && there is not null)
        {
            var cart = vehicle.Identifier.Contains("minecart");
            if (cart && Rails.IsRail(there))
                Vehicles.Place(item.Type.Name, world, x + 0.5, y, z + 0.5, 0);
            else if (!cart && IsWater(world, x, y, z))
                Vehicles.Place(item.Type.Name, world, x + 0.5, y + 0.9, z + 0.5, 0);
            else if (!cart && there.IsAir && IsWater(world, x, y - 1, z))
                Vehicles.Place(item.Type.Name, world, x + 0.5, y, z + 0.5, 0);
            else
                return null;
            return used;
        }
        return Decorations.Wear(world, x, y, z, item) ? used : null;
    }

    /// <summary>The waxed form of a copper block, null when it has none or is waxed.</summary>
    private static BlockType? Waxed(BlockType block)
    {
        var name = block.Name["minecraft:".Length..];
        if (!block.Name.StartsWith("minecraft:") || !name.Contains("copper") || name.StartsWith("waxed_"))
            return null;
        var waxed = name == "copper_block" ? "waxed_copper" : "waxed_" + name;
        return Blocks.ByName(waxed) is null ? null : Blocks.Get(waxed, [.. block.States.Select(s => (s.Key, s.Value))]);
    }

    // --- Lodestones ---

    private readonly Dictionary<int, (int Dimension, int X, int Y, int Z)> _lodestones = [];
    private string LodestoneFile => Path.Combine(World.Folder, "lodestones.txt");
    private bool _lodestonesRead;

    private Dictionary<int, (int Dimension, int X, int Y, int Z)> Lodestones()
    {
        if (_lodestonesRead)
            return _lodestones;
        _lodestonesRead = true;
        if (File.Exists(LodestoneFile))
            foreach (var line in File.ReadAllLines(LodestoneFile))
                if (line.Split(' ') is { Length: 5 } p && p.All(v => int.TryParse(v, out _)))
                    _lodestones[int.Parse(p[0])] = (int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4]));
        return _lodestones;
    }

    /// <summary>The tracking id of the lodestone at (x, y, z), the same for every compass bound to it.</summary>
    internal int TrackLodestone(World world, int x, int y, int z)
    {
        var known = Lodestones();
        var at = (world.Dimension, x, y, z);
        foreach (var (id, position) in known)
            if (position == at)
                return id;
        var next = known.Count == 0 ? 1 : known.Keys.Max() + 1;
        known[next] = at;
        File.AppendAllText(LodestoneFile, $"{next} {world.Dimension} {x} {y} {z}\n");
        return next;
    }

    /// <summary>Where the lodestone <paramref name="id"/> is (gophertunnel, MIT, packet/position_tracking_db_server_broadcast.go).</summary>
    internal byte[] LodestonePacket(int id)
    {
        var found = Lodestones().TryGetValue(id, out var at)
                    && WorldOf(at.Dimension).GetBlock(at.X, at.Y, at.Z)?.Name is null or "minecraft:lodestone"; // null: its chunk is not loaded
        var nbt = new OrderedDictionary<string, object>
        {
            ["version"] = (byte)1, ["dim"] = at.Dimension, ["id"] = $"0x{id:x8}", ["pos"] = new NbtList(3, [at.X, at.Y, at.Z]), ["status"] = (byte)(found ? 0 : 2),
        };
        return new BedrockWriter().VarUInt32(153).Byte((byte)(found ? 0 : 2)).VarInt32(id).Bytes(Nbt.Write(nbt, network: true)).ToArray();
    }
}
