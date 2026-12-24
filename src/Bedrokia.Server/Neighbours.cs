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
/// Blocks that answer a change beside them, and what water, heat and gravity do: sponges, concrete powder, coral, ice,
/// bubble columns, the dragon egg, scaffolding, falling snow. Sponge, coral and dragon egg rules from Dragonfly (MIT)
/// block/sponge.go, coral.go and dragon_egg.go, the others from the Minecraft wiki.
/// </summary>
public sealed partial class BedrokiaServer
{
    // Per block state, worked out once: 1 known, 2 reacts to its neighbours, 4 followed while loaded (see Watch).
    private static byte[] _natureFlags = [];

    private static byte NatureFlags(BlockType block)
    {
        var table = _natureFlags;
        if (block.Id >= table.Length)
        {
            var grown = new byte[Math.Max(Blocks.Count, block.Id + 1)];
            Array.Copy(table, grown, table.Length);
            _natureFlags = table = grown;
        }
        if (table[block.Id] == 0)
        {
            var name = Short(block);
            var reacts = name.EndsWith("_concrete_powder") || LiveCoral(name) || IsSpike(name) || name is "sponge" or "wet_sponge" or "scaffolding"
                or "soul_sand" or "magma" or "bubble_column" or "chorus_plant" or "pale_hanging_moss"
                or "jukebox";
            table[block.Id] = (byte)(1 | (reacts ? 2 : 0) | (Followed(name) ? 4 : 0));
        }
        return table[block.Id];
    }

    /// <summary>The block at (x, y, z) changed: it and its neighbours react.</summary>
    internal void NeighboursChanged(World world, int x, int y, int z)
    {
        for (var face = -1; face < 6; face++)
        {
            var (dx, dy, dz) = face < 0 ? (0, 0, 0) : BedrockConnection.FaceOffset(face);
            if (world.GetBlock(x + dx, y + dy, z + dz) is not { } block || block.IsAir)
                continue;
            var flags = NatureFlags(block);
            if (face < 0 && (flags & 4) != 0)
                Watch(world, x, y, z);
            if ((flags & 2) != 0)
                React(world, x + dx, y + dy, z + dz, block, Short(block));
            else if (face == 0 && IsWater(block))
                WakeColumn(world, x, y - 1, z);
        }
    }

    private void React(World world, int x, int y, int z, BlockType block, string name)
    {
        switch (name)
        {
            case "sponge":
                AbsorbWater(world, x, y, z, block);
                return;
            case "wet_sponge" when world.Dimension == 1:
                if (Form(world, x, y, z, Blocks.ByName("sponge")!))
                    BroadcastIn(world, Packets.LevelEvent(2020, x, y, z, 0)); // evaporated water
                return;
            case "scaffolding":
                Schedule(1, () => TickScaffolding(world, x, y, z));
                return;
            case "soul_sand" or "magma" or "bubble_column":
                WakeColumn(world, x, y, z);
                return;
            case "jukebox": // a chest may have come above
                Schedule(1, () => NextRecord(world, x, y, z, -1));
                return;
            case "chorus_plant":
                Reshape(world, x, y, z, ShapeChorus(world, x, y, z, block));
                return;
            case "pale_hanging_moss":
                Reshape(world, x, y, z, block.WithState("tip", world.GetBlock(x, y - 1, z)?.Name == block.Name ? 0 : 1));
                return;
        }
        if (IsSpike(name))
            Schedule(1, () => TickSpike(world, x, y, z));
        else if (name.EndsWith("_concrete_powder"))
        {
            if (WaterBeside(world, x, y, z, below: false))
                Form(world, x, y, z, Hardened(block));
        }
        else if (LiveCoral(name) && !world.IsWaterlogged(x, y, z) && !WaterBeside(world, x, y, z, below: true))
            After(world, x, y, z, 50, () =>
            {
                if (world.GetBlock(x, y, z) == block && !world.IsWaterlogged(x, y, z) && !WaterBeside(world, x, y, z, below: true))
                    Form(world, x, y, z, Renamed(block, "dead_" + name));
            });
    }

    /// <summary>The block of another name with the same states.</summary>
    internal static BlockType Renamed(BlockType block, string name)
    {
        var renamed = Blocks.ByName(name)!;
        foreach (var (key, value) in block.States)
            if (renamed.States.ContainsKey(key))
                renamed = renamed.WithState(key, value);
        return renamed;
    }

    /// <summary>Changes a block for a cause of nature, unless a plugin refuses it.</summary>
    internal bool Form(World world, int x, int y, int z, BlockType formed)
    {
        if (world.GetBlock(x, y, z) is not { } old)
            return false;
        if (Events.HasBlockForm)
        {
            var ev = new BlockFormEvent(new BlockPos(x, y, z), old.NetworkId, formed.NetworkId);
            if (!Events.OnBlockForm(ev))
                return false;
            formed = Blocks.ByNetworkId(ev.NewBlockId) ?? formed;
        }
        SetBlockAndUpdate(x, y, z, formed, world);
        return true;
    }

    // Only its look changes: the neighbours have nothing to answer to.
    private void Reshape(World world, int x, int y, int z, BlockType shaped)
    {
        if (world.GetBlock(x, y, z) != shaped && world.SetBlock(x, y, z, shaped))
            BroadcastIn(world, Packets.UpdateBlock(x, y, z, shaped.NetworkId));
    }

    // Things under way at a position, so that they are never scheduled twice.
    private readonly HashSet<(World, int, int, int)> _underWay = [];

    private void After(World world, int x, int y, int z, int ticks, Action action)
    {
        if (!_underWay.Add((world, x, y, z)))
            return;
        Schedule(ticks, () =>
        {
            _underWay.Remove((world, x, y, z));
            action();
        });
    }

    private static bool WaterBeside(World world, int x, int y, int z, bool below)
    {
        for (var face = below ? 0 : 1; face < 6; face++)
        {
            var (dx, dy, dz) = BedrockConnection.FaceOffset(face);
            if (IsWater(world.GetBlock(x + dx, y + dy, z + dz)) || world.IsWaterlogged(x + dx, y + dy, z + dz))
                return true;
        }
        return false;
    }

    private static bool LiveCoral(string name) => !name.StartsWith("dead_")
        && (name.EndsWith("_coral") || name.EndsWith("_coral_block") || name.EndsWith("_coral_fan") || name.EndsWith("_coral_wall_fan"));

    private static BlockType Hardened(BlockType powder) => Blocks.ByName(powder.Name[..^"_powder".Length])!;

    // --- Sponge: up to 65 blocks of water, at most 7 away ---

    private void AbsorbWater(World world, int x, int y, int z, BlockType sponge)
    {
        if (!WaterBeside(world, x, y, z, below: true) || !Form(world, x, y, z, Blocks.ByName("wet_sponge")!))
            return;
        var queue = new Queue<(int X, int Y, int Z, int Distance)>();
        var seen = new HashSet<(int, int, int)> { (x, y, z) };
        queue.Enqueue((x, y, z, 0));
        var absorbed = 0;
        while (queue.Count > 0 && absorbed < 65)
        {
            var (cx, cy, cz, distance) = queue.Dequeue();
            for (var face = 0; face < 6 && absorbed < 65; face++)
            {
                var (dx, dy, dz) = BedrockConnection.FaceOffset(face);
                int nx = cx + dx, ny = cy + dy, nz = cz + dz;
                if (!seen.Add((nx, ny, nz)) || world.GetBlock(nx, ny, nz) is not { } next)
                    continue;
                if (IsWater(next))
                    SetBlockAndUpdate(nx, ny, nz, Blocks.Air, world);
                else if (world.IsWaterlogged(nx, ny, nz) && next.Name is not ("minecraft:kelp" or "minecraft:bubble_column"))
                    SetWaterlogged(world, nx, ny, nz, false);
                else
                    continue; // ponytail: kelp and bubble columns stay, vanilla takes them too
                absorbed++;
                if (distance < 6)
                    queue.Enqueue((nx, ny, nz, distance + 1));
            }
        }
        PlaySound("sponge.absorb", x + 0.5, y + 0.5, z + 0.5, world);
    }

    // --- Bubble columns: soul sand pushes up, magma drags down ---

    private void WakeColumn(World world, int x, int y, int z)
    {
        while (world.GetBlock(x, y, z)?.Name == "minecraft:bubble_column")
            y--;
        if (world.GetBlock(x, y, z) is not { } bottom || world.GetBlock(x, y + 1, z) is not { } first)
            return;
        if (bottom.Name is "minecraft:soul_sand" or "minecraft:magma" ? Fluids.IsSource(first) && IsWater(first) || first.Name == "minecraft:bubble_column"
                : first.Name == "minecraft:bubble_column")
            After(world, x, y, z, 5, () => TickColumn(world, x, y, z));
    }

    private void TickColumn(World world, int x, int y, int z)
    {
        var column = world.GetBlock(x, y, z)?.Name switch
        {
            "minecraft:soul_sand" => Blocks.Get("bubble_column", ("drag_down", 0)), "minecraft:magma" => Blocks.Get("bubble_column", ("drag_down", 1)), _ => null,
        };
        for (var cy = y + 1; cy <= Chunk.MaxY && world.GetBlock(x, cy, z) is { } block; cy++)
        {
            var bubbles = block.Name == "minecraft:bubble_column";
            if (!bubbles && (column is null || !IsWater(block) || !Fluids.IsSource(block)))
                break;
            if (block == column)
                continue;
            // Water stays in the same place as the bubbles, as Bedrock stores it.
            world.SetBlock(x, cy, z, column ?? Fluids.Source("water"));
            BroadcastIn(world, Packets.UpdateBlock(x, cy, z, (column ?? Fluids.Source("water")).NetworkId));
            if (column is not null)
                SetWaterlogged(world, x, cy, z, true);
            else
                world.Fluids.Wake(x, cy, z);
        }
    }

    // --- Heat: ice and snow melt near a strong light ---

    /// <summary>
    /// Light from the blocks around, at least <paramref name="over"/> + 1, looked for as far as that can come from.
    /// ponytail: no light engine, walls do not stop it.
    /// </summary>
    private static bool LitOver(World world, int x, int y, int z, int over)
    {
        var light = MobManager.LightById();
        var reach = 14 - over;
        for (var dx = -reach; dx <= reach; dx++)
        for (var dy = -reach + Math.Abs(dx); dy <= reach - Math.Abs(dx); dy++)
        {
            var rest = reach - Math.Abs(dx) - Math.Abs(dy);
            for (var dz = -rest; dz <= rest; dz++)
                if (world.GetBlock(x + dx, y + dy, z + dz) is { } block && light[block.Id] - Math.Abs(dx) - Math.Abs(dy) - Math.Abs(dz) > over)
                    return true;
        }
        return false;
    }

    private void Melt(World world, int x, int y, int z) =>
        Form(world, x, y, z, world.Dimension == 1 ? Blocks.Air : Fluids.Source("water"));

    /// <summary>Random tick of what melts, oxidises, opens, hatches... in the files beside this one; false when the block is none of them.</summary>
    private bool TickNature(World world, int x, int y, int z, BlockType block)
    {
        var name = Short(block);
        if (Oxidises(name))
            Oxidise(world, x, y, z, block);
        else if (IsSpike(name))
            GrowSpike(world, x, y, z, block, name);
        else
            switch (name)
            {
                case "ice":
                    if (LitOver(world, x, y, z, 11))
                        Melt(world, x, y, z);
                    break;
                case "snow_layer":
                    if (LitOver(world, x, y, z, 11))
                        Form(world, x, y, z, Blocks.Air);
                    break;
                case "frosted_ice":
                    if (_blockRandom.Next(3) != 0)
                        break;
                    if (State(block, "age") < 3)
                        SetBlockAndUpdate(x, y, z, block.WithState("age", State(block, "age") + 1), world);
                    else
                        Melt(world, x, y, z);
                    break;
                case "open_eyeblossom" or "closed_eyeblossom":
                    TurnEyeblossom(world, x, y, z, block, spread: true);
                    break;
                case "turtle_egg":
                    TickTurtleEgg(world, x, y, z, block);
                    break;
                default:
                    return false;
            }
        return true;
    }

    /// <summary>
    /// Water sources with air above, in a circle, turn to frosted ice, which melts later (Frost Walker, cold sulfur cubes).
    /// </summary>
    // ponytail: the melting is not saved; ice formed just before a restart, or in a chunk unloaded meanwhile, stays.
    internal void FreezeWater(World world, int cx, int y, int cz, int radius, Func<int, int, bool>? refused = null)
    {
        var ice = Blocks.Get("frosted_ice", ("age", 0));
        for (var x = cx - radius; x <= cx + radius; x++)
        for (var z = cz - radius; z <= cz + radius; z++)
        {
            if ((x - cx) * (x - cx) + (z - cz) * (z - cz) > radius * radius || refused?.Invoke(x, z) == true
                || world.GetBlock(x, y, z) is not { Name: "minecraft:water" or "minecraft:flowing_water" } water || !Fluids.IsSource(water)
                || world.GetBlock(x, y + 1, z) is not { IsAir: true }
                || Events.HasBlockForm && !Events.OnBlockForm(new BlockFormEvent(new BlockPos(x, y, z), water.NetworkId, ice.NetworkId)))
                continue;
            SetBlockAndUpdate(x, y, z, ice, world);
            var (ix, iz) = (x, z);
            Schedule(60 + Random.Shared.Next(60), () =>
            {
                if (world.GetBlock(ix, y, iz)?.Name == "minecraft:frosted_ice")
                    SetBlockAndUpdate(ix, y, iz, Fluids.Source("water"), world);
            });
        }
    }

    private static bool TicksNature(string name) => Oxidises(name) || name is "icicle" or "sulfur_spike" or "ice" or "snow_layer" or "frosted_ice"
        or "open_eyeblossom" or "closed_eyeblossom" or "turtle_egg";

    /// <summary>What a block leaves when a player breaks it: ice its water, turtle eggs the others of the nest.</summary>
    internal void AfterBreak(BedrockConnection player, World world, int x, int y, int z, BlockType broken)
    {
        if (broken.Name is "minecraft:ice" or "minecraft:frosted_ice" && player.GameMode == GameMode.Survival && world.Dimension != 1
            && Enchanting.Level(player.Inventory.Held, "silk_touch") == 0
            && world.GetBlock(x, y - 1, z) is { } under && (BlockPhysics.IsSolid(under) || Fluids.IsLiquid(under)))
            SetBlockAndUpdate(x, y, z, Fluids.Source("water"), world);
        if (broken.Name == "minecraft:turtle_egg" && player.GameMode == GameMode.Survival && Array.IndexOf(EggCounts, broken.States["turtle_egg_count"]) is > 0 and var eggs)
            SetBlockAndUpdate(x, y, z, broken.WithState("turtle_egg_count", EggCounts[eggs - 1]), world);
        NeighboursChanged(world, x, y, z);
        Vibrate(world, x, y, z, 12, "block_destroy", player);
    }

    // --- Dragon egg ---

    /// <summary>A touched dragon egg goes to a free place at most 15 blocks away; false when it finds none.</summary>
    internal bool TeleportDragonEgg(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:dragon_egg" } egg)
            return false;
        for (var i = 0; i < 1000; i++)
        {
            int tx = x + _blockRandom.Next(16) - _blockRandom.Next(16), ty = y + _blockRandom.Next(8) - _blockRandom.Next(8), tz = z + _blockRandom.Next(16) - _blockRandom.Next(16);
            if (ty is <= Chunk.MinY or > Chunk.MaxY || world.GetBlock(tx, ty, tz) is not { IsAir: true })
                continue;
            SetBlockAndUpdate(x, y, z, Blocks.Air, world);
            SetBlockAndUpdate(tx, ty, tz, egg, world);
            // The particles between both places, as Dragonfly packs them.
            int dx = tx - x, dy = ty - y, dz = tz - z;
            BroadcastIn(world, Packets.LevelEvent(2010, x, y, z, Math.Abs(dx) << 16 | Math.Abs(dy) << 8 | Math.Abs(dz)
                | (dx < 0 ? 1 << 24 : 0) | (dy < 0 ? 1 << 25 : 0) | (dz < 0 ? 1 << 26 : 0)));
            ApplyGravity(tx, ty, tz, world);
            return true;
        }
        return false;
    }

    // --- Falling blocks ---

    /// <summary>What a block that fell on <paramref name="target"/> becomes: powder hardens in water, suspicious sand breaks, snow piles up.</summary>
    internal BlockType Landed(World world, int x, int y, int z, BlockType block, BlockType? target)
    {
        var name = Short(block);
        if (name.EndsWith("_concrete_powder") && (IsWater(target) || WaterBeside(world, x, y, z, below: false)))
            return Hardened(block);
        if (name is "suspicious_sand" or "suspicious_gravel")
            return Blocks.Air; // breaks, with nothing left of it
        if (IsSpike(name))
        {
            // ponytail: a falling spike hurts nobody yet, its damage is not in the pages read.
            DropItem(ItemStack.Of(block.Name)!, x + 0.5f, y + 0.25f, z + 0.5f, world: world);
            return Blocks.Air;
        }
        if (name == "snow_layer" && target?.Name == block.Name)
            return block.WithState("height", Math.Min(7, State(block, "height") + State(target, "height") + 1));
        return block;
    }

    // --- Scaffolding: at most 6 blocks aside of a pile that stands on the ground ---

    private void TickScaffolding(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:scaffolding" } block || world.GetBlock(x, y - 1, z) is not { } below)
            return;
        var stability = 7;
        if (below.Name == block.Name)
            stability = State(below, "stability");
        else if (BlockPhysics.IsSolid(below))
            stability = 0;
        else
            foreach (var (dx, dz) in Horizontal)
                if (world.GetBlock(x + dx, y, z + dz) is { } side && side.Name == block.Name)
                    stability = Math.Min(stability, State(side, "stability") + 1);
        if (stability >= 7)
        {
            BroadcastIn(world, Packets.LevelEvent(2001, x, y, z, unchecked((int)block.NetworkId)));
            SetBlockAndUpdate(x, y, z, Blocks.Air, world);
            DropItem(ItemStack.Of("scaffolding")!, x + 0.5f, y + 0.25f, z + 0.5f, world: world); // ponytail: vanilla lets some fall as blocks
            return;
        }
        var shaped = block.WithState("stability", stability).WithState("bottom", stability > 0 && below.Name != block.Name ? 1 : 0);
        if (shaped != block)
            SetBlockAndUpdate(x, y, z, shaped, world);
    }
}
