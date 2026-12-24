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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>
/// The pale garden and what hatches: creaking hearts, eyeblossoms, hanging moss, dried ghasts, sniffer and turtle eggs,
/// frog spawn, firefly bushes, and the spikes of the sulfur and ice caves. Times and chances from the Minecraft wiki.
/// </summary>
public sealed partial class BedrokiaServer
{
    // --- Blocks followed while their chunk is loaded ---

    private readonly HashSet<(World World, int X, int Y, int Z)> _followed = [];

    private static bool Followed(string name) => name is "creaking_heart" or "dried_ghast" or "sniffer_egg" or "frog_spawn" or "potent_sulfur"
        or "sculk_sensor" or "calibrated_sculk_sensor" or "sculk_shrieker" or "sculk_catalyst";

    /// <summary>Is this a block to <see cref="Watch"/>, when a chunk is read (any thread)?</summary>
    internal static bool IsFollowed(BlockType block) => (NatureFlags(block) & 4) != 0;

    /// <summary>Follows the block at (x, y, z) until it goes or its chunk is unloaded.</summary>
    internal void Watch(World world, int x, int y, int z) => _followed.Add((world, x, y, z));

    private void TickFollowed()
    {
        if (_followed.Count == 0)
            return;
        if (CurrentTick % 5 == 0)
            FeelSteps();
        if (CurrentTick % 20 != 0)
        {
            TickGeysers();
            return;
        }
        _geysers.Clear(); // those erupting come back below
        foreach (var at in _followed.ToArray()) // a copy: they change blocks
        {
            var (world, x, y, z) = at;
            if (world.GetBlock(x, y, z) is not { } block || !IsFollowed(block))
            {
                _followed.Remove(at);
                continue;
            }
            switch (Short(block))
            {
                case "creaking_heart":
                    TickHeart(world, x, y, z, block);
                    break;
                case "dried_ghast":
                    After(world, x, y, z, 5000, () => Hydrate(world, x, y, z));
                    break;
                case "sniffer_egg": // 20 minutes, 10 on moss, in three steps
                    After(world, x, y, z, (world.GetBlock(x, y - 1, z)?.Name == "minecraft:moss_block" ? 4000 : 8000) + _blockRandom.Next(300), () => CrackSniffer(world, x, y, z));
                    break;
                case "frog_spawn":
                    After(world, x, y, z, 3600 + _blockRandom.Next(8400), () => HatchFrogs(world, x, y, z));
                    break;
                case "potent_sulfur":
                    TickSulfur(world, x, y, z, block);
                    break;
            }
        }
    }

    private void SpawnBaby(MobKind kind, World world, double x, double y, double z)
    {
        if (Mobs.Spawn(kind, x, y, z, world) is not { } baby)
            return;
        baby.Persistent = true;
        if (kind == MobKind.Tadpole)
            return;
        MobManager.MakeBaby(baby);
    }

    // --- Creaking heart ---

    private static bool IsNight(World world) => world.Dimension == 0 && world.Time % 24000 is >= 12500 and <= 23500; // as the mobs count it

    private void TickHeart(World world, int x, int y, int z, BlockType block)
    {
        // Alive between two pale oak logs in line with it.
        var (dx, dy, dz) = block.States["pillar_axis"] switch { "x" => (1, 0, 0), "z" => (0, 0, 1), _ => (0, 1, 0) };
        bool Holds(int side) => world.GetBlock(x + dx * side, y + dy * side, z + dz * side) is { } log && log.Name.Contains("pale_oak_")
            && (log.Name.EndsWith("_log") || log.Name.EndsWith("_wood")) && Equals(log.States["pillar_axis"], block.States["pillar_axis"]);
        var state = !Holds(1) || !Holds(-1) ? "uprooted" : IsNight(world) ? "awake" : "dormant";
        if (!Equals(block.States["creaking_heart_state"], state))
            SetBlockAndUpdate(x, y, z, block.WithState("creaking_heart_state", state), world);
        if (state != "awake" || Mobs.All.Any(m => !m.Dead && m.World == world && m.Heart == (x, y, z))
            || !_players.Any(p => p.IsInGame && !p.Dead && p.World == world && p.GameMode != GameMode.Spectator && p.Position is var (px, py, pz)
                                  && (px - x) * (px - x) + (py - y) * (py - y) + (pz - z) * (pz - z) < 32 * 32))
            return;
        for (var i = 0; i < 5; i++)
        {
            int cx = x + _blockRandom.Next(-16, 17), cz = z + _blockRandom.Next(-16, 17);
            for (var cy = y + 8; cy >= y - 8; cy--)
            {
                bool Free(int up) => world.GetBlock(cx, cy + up, cz) is { } b && !BlockPhysics.IsSolid(b) && !Fluids.IsLiquid(b);
                if (!BlockPhysics.IsSolid(world.GetBlock(cx, cy - 1, cz)) || !Free(0) || !Free(1) || !Free(2))
                    continue;
                if (Mobs.Spawn(MobKind.Creaking, cx + 0.5, cy, cz + 0.5, world) is not { } creaking)
                    return;
                (creaking.Heart, creaking.HeartSearched) = ((x, y, z), true);
                PlaySound("block.creaking_heart.spawn_mob", x + 0.5, y + 0.5, z + 0.5, world);
                return;
            }
        }
    }

    // --- Eyeblossoms: open at night, those around follow one another ---

    private void TurnEyeblossom(World world, int x, int y, int z, BlockType block, bool spread)
    {
        var opens = IsNight(world);
        if (world.Dimension != 0 || block.Name == "minecraft:open_eyeblossom" == opens)
            return;
        if (!Form(world, x, y, z, Blocks.ByName(opens ? "open_eyeblossom" : "closed_eyeblossom")!))
            return;
        PlaySound(opens ? "block.eyeblossom.open_long" : "block.eyeblossom.close_long", x + 0.5, y + 0.5, z + 0.5, world);
        for (var dx = -3; spread && dx <= 3; dx++)
        for (var dy = -2; dy <= 2; dy++)
        for (var dz = -3; dz <= 3; dz++)
        {
            int nx = x + dx, ny = y + dy, nz = z + dz;
            if (world.GetBlock(nx, ny, nz) != block)
                continue;
            var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            After(world, nx, ny, nz, _blockRandom.Next((int)(distance * 5), (int)(distance * 10) + 1), () =>
            {
                if (world.GetBlock(nx, ny, nz) == block)
                    TurnEyeblossom(world, nx, ny, nz, block, spread: true);
            });
        }
    }

    /// <summary>Bone meal on hanging moss (one more block down), firefly bushes and shelf mushrooms; null when it is none of them.</summary>
    private bool? BoneMealNature(World world, int x, int y, int z, BlockType block, string name)
    {
        switch (name)
        {
            case "pale_hanging_moss":
                while (world.GetBlock(x, y - 1, z)?.Name == block.Name)
                    y--;
                return world.GetBlock(x, y - 1, z) is { IsAir: true } && GrowInto(world, x, y - 1, z, block.WithState("tip", 1), true);
            case "firefly_bush":
                var free = Horizontal.Where(d => world.GetBlock(x + d.X, y, z + d.Z) is { IsAir: true }
                    && MossReplaces(Short(world.GetBlock(x + d.X, y - 1, z + d.Z))) && !Redstone.Conducts(world.GetBlock(x + d.X, y, z + d.Z))).ToList();
                return free.Count > 0 && free[_blockRandom.Next(free.Count)] is var (dx, dz) && GrowInto(world, x + dx, y, z + dz, block, true);
            case "shelf_mushroom":
                return State(block, "growth") == 0 && GrowInto(world, x, y, z, block.WithState("growth", 1), true);
        }
        return null;
    }

    // --- Dried ghast: 20 minutes in water make a ghastling; out of it, it dries again ---

    private void Hydrate(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:dried_ghast" } ghast)
            return;
        var level = State(ghast, "rehydration_level") + (world.IsWaterlogged(x, y, z) ? 1 : -1);
        if (level < 0)
            return;
        if (level <= 3)
        {
            SetBlockAndUpdate(x, y, z, ghast.WithState("rehydration_level", level), world);
            PlaySound("block.dried_ghast.state_change", x + 0.5, y + 0.5, z + 0.5, world);
            return;
        }
        SetBlockAndUpdate(x, y, z, Blocks.Air, world);
        SpawnBaby(MobKind.HappyGhast, world, x + 0.5, y, z + 0.5);
        PlaySound("mob.ghastling.spawn", x + 0.5, y + 0.5, z + 0.5, world);
    }

    // --- Eggs ---

    private static string? Cracked(BlockType egg) => egg.States["cracked_state"] switch { "no_cracks" => "cracked", "cracked" => "max_cracked", _ => null };

    private void CrackSniffer(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:sniffer_egg" } egg)
            return;
        if (Cracked(egg) is { } next)
        {
            SetBlockAndUpdate(x, y, z, egg.WithState("cracked_state", next), world);
            PlaySound("block.sniffer_egg.crack", x + 0.5, y + 0.5, z + 0.5, world);
            return;
        }
        SetBlockAndUpdate(x, y, z, Blocks.Air, world);
        PlaySound("block.sniffer_egg.hatch", x + 0.5, y + 0.5, z + 0.5, world);
        SpawnBaby(MobKind.Sniffer, world, x + 0.5, y, z + 0.5);
    }

    private static readonly string[] EggCounts = ["one_egg", "two_egg", "three_egg", "four_egg"];

    // On sand, nearly always at the end of the night, else one time in 500.
    private void TickTurtleEgg(World world, int x, int y, int z, BlockType egg)
    {
        if (world.GetBlock(x, y - 1, z)?.Name is not ("minecraft:sand" or "minecraft:red_sand" or "minecraft:suspicious_sand")
            || world.Time % 24000 is < 21062 or > 21905 && _blockRandom.Next(500) != 0)
            return;
        if (Cracked(egg) is { } next)
        {
            SetBlockAndUpdate(x, y, z, egg.WithState("cracked_state", next), world);
            PlaySound("block.turtle_egg.crack", x + 0.5, y + 0.5, z + 0.5, world);
            return;
        }
        SetBlockAndUpdate(x, y, z, Blocks.Air, world);
        PlaySound("mob.turtle_baby.born", x + 0.5, y + 0.5, z + 0.5, world);
        for (var i = Array.IndexOf(EggCounts, egg.States["turtle_egg_count"]); i >= 0; i--)
            SpawnBaby(MobKind.Turtle, world, x + 0.3 + i * 0.2, y, z + 0.3);
    }

    private void HatchFrogs(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z)?.Name != "minecraft:frog_spawn")
            return;
        SetBlockAndUpdate(x, y, z, Blocks.Air, world);
        PlaySound("hatch.frog_spawn", x + 0.5, y + 0.5, z + 0.5, world);
        for (var i = 2 + _blockRandom.Next(4); i > 0; i--)
            SpawnBaby(MobKind.Tadpole, world, x + 0.2 + _blockRandom.NextDouble() * 0.6, y - 0.5, z + 0.2 + _blockRandom.NextDouble() * 0.6);
    }

    // --- Potent sulfur (Minecraft wiki): gas over shallow water, geysers over magma or lava ---

    private void TickSulfur(World world, int x, int y, int z, BlockType block)
    {
        var depth = 0;
        while (depth < 5 && world.GetBlock(x, y + 1 + depth, z) is { } water && IsWater(water) && Fluids.IsSource(water))
            depth++;
        var open = depth is >= 1 and <= 4 && world.GetBlock(x, y + 1 + depth, z) is { IsAir: true };
        var under = world.GetBlock(x, y - 1, z);
        var state = depth == 0 ? "dry" : "wet";
        if (open && under is { Name: "minecraft:lava" })
            state = "continuous";
        else if (open && under is { Name: "minecraft:magma" })
        {
            var own = new Random(HashCode.Combine(x, y, z)); // each block has its own rhythm
            int dormant = 10 * (depth - 1) + own.Next(15, 31), erupting = depth - 1 + own.Next(1, 3);
            state = CurrentTick / 20 % (dormant + erupting) < dormant ? "dormant" : "erupting";
        }
        if (!Equals(block.States["potent_sulfur_state"], state))
            SetBlockAndUpdate(x, y, z, block.WithState("potent_sulfur_state", state), world);
        if (!open)
            return;
        if (state is "erupting" or "continuous")
            Erupt(world, x, y, z, depth, state, starts: !Equals(block.States["potent_sulfur_state"], state));
        foreach (var player in _players)
        {
            if (!player.IsInGame || player.Dead || player.World != world || player.GameMode is GameMode.Creative or GameMode.Spectator)
                continue;
            var (px, eyes, pz) = player.Position;
            int bx = (int)Math.Floor(px), bz = (int)Math.Floor(pz), surface = y + depth;
            if (Math.Abs(bx - x) <= 3 && Math.Abs(bz - z) <= 3 && Math.Abs(eyes - BedrockConnection.EyeHeight / 2 - surface) < 2
                && IsWater(world.GetBlock(bx, surface, bz)) && world.GetBlock(bx, surface + 1, bz) is { IsAir: true })
                player.AddEffect(new EffectInstance(EffectType.Nausea, 0, 80));
        }
    }

    // --- Sulfur spikes and icicles ---

    private static bool IsSpike(string name) => name is "sulfur_spike" or "icicle";

    // Reshapes a spike after a change beside it, or lets it go when nothing holds it any more.
    private void TickSpike(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { } block || !IsSpike(Short(block)))
            return;
        var hanging = State(block, "hanging") == 1;
        var toRoot = hanging ? 1 : -1;
        bool Same(int at) => world.GetBlock(x, at, z) is { } b && b.Name == block.Name && State(b, "hanging") == State(block, "hanging");
        var root = !Same(y + toRoot);
        if (root && world.GetBlock(x, y + toRoot, z) is { } holder && !BlockPhysics.IsSolid(holder))
        {
            if (hanging)
            {
                DropSpike(world, x, y, z, block);
                return;
            }
            SetBlockAndUpdate(x, y, z, Blocks.Air, world); // the next segment follows on its own turn
            foreach (var drop in DropRules.Drops(block, null, _blockRandom))
                DropItem(drop, x + 0.5f, y + 0.25f, z + 0.5f, world: world);
            return;
        }
        // From its end: tip (merged when it meets another), frustum, middles, and the base against the block.
        string thickness;
        if (!Same(y - toRoot))
            thickness = world.GetBlock(x, y - toRoot, z) is { } met && met.Name == block.Name ? "merge" : "tip";
        else if (!Same(y - 2 * toRoot))
            thickness = "frustum";
        else
            thickness = root ? "base" : "middle";
        var shaped = block.WithState("dripstone_thickness", thickness).WithState("attached_bit", root ? 1 : 0);
        if (shaped != block)
            SetBlockAndUpdate(x, y, z, shaped, world);
    }

    // A hanging spike falls from (x, y, z) down, its tip first: the segments must not land on one another.
    private void DropSpike(World world, int x, int y, int z, BlockType block)
    {
        var end = y;
        while (world.GetBlock(x, end - 1, z) is { } next && next.Name == block.Name && State(next, "hanging") == 1)
            end--;
        for (; end <= y; end++)
        {
            var segment = world.GetBlock(x, end, z)!;
            SetBlockAndUpdate(x, end, z, Blocks.Air, world);
            world.FallingBlocks.Spawn(x, end, z, segment);
        }
    }

    // The tip of a spike hanging under its own block (sulfur, packed ice) grows down to 3 or 5 blocks.
    private void GrowSpike(World world, int x, int y, int z, BlockType block, string name)
    {
        if (State(block, "hanging") == 0)
            return; // ponytail: no stalagmite rises to meet it
        if (name == "icicle" && world.GetBlock(x, y + 1, z)?.Name == block.Name && (world.Dimension == 1 || LitOver(world, x, y, z, 4)
            || world.GetBlock(x, y - 1, z)?.Name == "minecraft:magma" || world.GetBlock(x, y - 2, z)?.Name == "minecraft:magma"))
        {
            DropSpike(world, x, y, z, block);
            return;
        }
        if (_blockRandom.Next(5625) >= 64 || world.GetBlock(x, y - 1, z) is not { IsAir: true })
            return;
        var length = 1;
        while (world.GetBlock(x, y + length, z)?.Name == block.Name)
            length++;
        if (length < (name == "icicle" ? 5 : 3) && world.GetBlock(x, y + length, z)?.Name == (name == "icicle" ? "minecraft:packed_ice" : "minecraft:sulfur"))
            GrowInto(world, x, y - 1, z, block.WithState("dripstone_thickness", "tip").WithState("attached_bit", 0));
    }
}
