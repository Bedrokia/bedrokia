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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server;

public sealed partial class BedrokiaServer
{
    /// <summary>One growth of a sapling, azalea or propagule: its first stage, then its own tree when there is room for it.</summary>
    private void GrowSapling(World world, int x, int y, int z, BlockType block, string name)
    {
        if (block.States.ContainsKey("age_bit") && State(block, "age_bit") == 0)
        {
            // Dark oak and pale oak grow from four saplings only: a lone one stays as it is.
            if (name is not ("dark_oak_sapling" or "pale_oak_sapling") || SaplingTree.Square(world, x, y, z, block.Name) is not null)
                GrowInto(world, x, y, z, block.WithState("age_bit", 1));
            return;
        }
        if (Events.HasTreeGrow && !Events.OnTreeGrow(new TreeGrowEvent(new BlockPos(x, y, z), block.NetworkId))
            || Events.HasBlockGrow && !Events.OnBlockGrow(new BlockGrowEvent(new BlockPos(x, y, z), block, Blocks.Air)))
            return;
        new SaplingTree(this, world, _blockRandom).Grow(name, x, y, z);
    }
}

/// <summary>
/// The trees saplings grow into, with the values of Bedrock's own tree features: a port of Dragonfly (MIT)
/// block/sapling_tree.go. The mangrove and azalea trees are not in it: their sizes come from the Minecraft wiki.
/// </summary>
/// <remarks>ponytail: mangrove and azalea trees have the vanilla proportions, not its exact shapes; no bee nests.</remarks>
internal sealed class SaplingTree(BedrokiaServer server, World world, Random random)
{
    private static readonly (int X, int Z)[] Directions = [(0, 1), (-1, 0), (0, -1), (1, 0)];

    private BlockType _log = Blocks.Air, _leaves = Blocks.Air;

    // --- What a tree may take ---

    private static bool Soil(BlockType? block) => block?.Name is "minecraft:grass_block" or "minecraft:dirt" or "minecraft:coarse_dirt"
        or "minecraft:dirt_with_roots" or "minecraft:podzol" or "minecraft:farmland" or "minecraft:mud" or "minecraft:muddy_mangrove_roots"
        or "minecraft:moss_block" or "minecraft:pale_moss_block" or "minecraft:mycelium" or "minecraft:clay";

    private static bool IsLeaves(BlockType block) => block.Name.Contains("leaves");

    private static bool Plant(BlockType block) => block.Name.EndsWith("_sapling") || block.Name is "minecraft:vine" or "minecraft:short_grass"
        or "minecraft:fern" or "minecraft:tall_grass" or "minecraft:large_fern" or "minecraft:azalea" or "minecraft:flowering_azalea"
        or "minecraft:mangrove_propagule";

    // Checked before anything is placed.
    private bool Passes(int x, int y, int z) =>
        y <= Chunk.MaxY && world.GetBlock(x, y, z) is { } b && (b.IsAir || IsLeaves(b) || Plant(b) || Soil(b));

    private bool Replaceable(int x, int y, int z) => world.GetBlock(x, y, z) is { } b
        && (b.IsAir || IsLeaves(b) || Plant(b) || b.Name is "minecraft:water" or "minecraft:flowing_water" or "minecraft:snow_layer");

    private bool Air(int x, int y, int z) => world.GetBlock(x, y, z) is { IsAir: true };

    private bool AirOrLeaves(int x, int y, int z) => world.GetBlock(x, y, z) is { } b && (b.IsAir || IsLeaves(b));

    private void Set(int x, int y, int z, BlockType block)
    {
        if (world.GetBlock(x, y, z) != block && world.SetBlock(x, y, z, block))
            server.BroadcastIn(world, Packets.UpdateBlock(x, y, z, block.NetworkId));
    }

    private bool Log(int x, int y, int z, string axis = "y")
    {
        if (!Replaceable(x, y, z))
            return false;
        Set(x, y, z, _log.WithState("pillar_axis", axis));
        return true;
    }

    private bool Leaf(int x, int y, int z)
    {
        if (!AirOrLeaves(x, y, z))
            return false;
        Set(x, y, z, _leaves);
        return true;
    }

    private int Next(int min, int max) => min >= max - 1 ? min : random.Next(min, max); // the maximum is left out

    private bool Roll(double percent) => random.NextDouble() * 100 < percent;

    private bool Room(int x, int y, int z, int height)
    {
        if (!Soil(world.GetBlock(x, y - 1, z)))
            return false;
        for (var ly = y; ly <= y + height + 1; ly++)
        {
            var r = ly >= y + height - 1 ? 2 : ly == y ? 0 : 1;
            for (var lx = x - r; lx <= x + r; lx++)
            for (var lz = z - r; lz <= z + r; lz++)
                if (!Passes(lx, ly, lz))
                    return false;
        }
        return true;
    }

    /// <summary>North west corner of a two by two square of saplings that (x, y, z) is part of.</summary>
    internal static (int X, int Z)? Square(World world, int x, int y, int z, string sapling)
    {
        foreach (var (cx, cz) in new[] { (x, z), (x - 1, z), (x, z - 1), (x - 1, z - 1) })
            if (world.GetBlock(cx, y, cz)?.Name == sapling && world.GetBlock(cx + 1, y, cz)?.Name == sapling
                && world.GetBlock(cx, y, cz + 1)?.Name == sapling && world.GetBlock(cx + 1, y, cz + 1)?.Name == sapling)
                return (cx, cz);
        return null;
    }

    private void Wood(string wood, string? leaves = null)
    {
        _log = Blocks.Get(wood + "_log", ("pillar_axis", "y"));
        _leaves = LeavesOf(leaves ?? wood + "_leaves");
    }

    private static BlockType LeavesOf(string name) => Blocks.Get(name, ("persistent_bit", 0), ("update_bit", 0));

    /// <summary>Grows the tree of a sapling; false when there is no room for it (nothing changed then).</summary>
    public bool Grow(string sapling, int x, int y, int z)
    {
        var square = Square(world, x, y, z, "minecraft:" + sapling);
        switch (sapling)
        {
            case "oak_sapling":
                Wood("oak");
                return Simple(x, y, z, Next(4, 7), vines: false);
            case "birch_sapling":
                Wood("birch");
                return Simple(x, y, z, Next(5, 8), vines: false);
            case "jungle_sapling":
                Wood("jungle");
                return square is { } j ? MegaJungle(j.X, y, j.Z) : Simple(x, y, z, Next(4, 11), vines: true);
            case "spruce_sapling":
                Wood("spruce");
                return square is { } s ? MegaSpruce(s.X, y, s.Z) : Spruce(x, y, z);
            case "acacia_sapling":
                Wood("acacia");
                return Acacia(x, y, z);
            case "dark_oak_sapling" or "pale_oak_sapling":
                Wood(sapling[..^"_sapling".Length]);
                return square is { } d && Roofed(d.X, y, d.Z);
            case "cherry_sapling":
                Wood("cherry");
                return Cherry(x, y, z);
            case "poplar_sapling":
                Wood("poplar", new[] { "red", "orange", "yellow" }[random.Next(3)] + "_poplar_leaves");
                return Poplar(x, y, z);
            case "mangrove_propagule":
                Wood("mangrove");
                return Mangrove(x, y, z);
            case "azalea" or "flowering_azalea":
                Wood("oak", "azalea_leaves");
                return Azalea(x, y, z);
        }
        return false;
    }

    private void Dirt(int x, int y, int z)
    {
        if (Soil(world.GetBlock(x, y, z)))
            Set(x, y, z, Blocks.Dirt);
    }

    // A vine on each of the sides given (west, east, north, south) that is open.
    private void Vines(int x, int y, int z, double chance, int steps, bool west = true, bool east = true, bool north = true, bool south = true)
    {
        foreach (var (open, dx, dz, bits) in new[] { (west, -1, 0, 8), (east, 1, 0, 2), (north, 0, -1, 1), (south, 0, 1, 4) })
            if (open && Roll(chance))
                for (var i = 0; i < steps && Air(x + dx, y - i, z + dz); i++)
                    Set(x + dx, y - i, z + dz, Blocks.Get("vine", ("vine_direction_bits", bits)));
    }

    // --- Oak, birch, jungle ---

    private bool Simple(int x, int y, int z, int height, bool vines)
    {
        if (!Room(x, y, z, height))
            return false;
        for (var i = 0; i < height; i++)
            if (Log(x, y + i, z) && vines)
                Vines(x, y + i, z, 33.33, 1);
        for (var pass = 0; pass < (vines ? 2 : 1); pass++) // the vines hang off the finished canopy
            for (var row = -3; row <= 0; row++)
            {
                var r = 1 - row / 2;
                for (var dx = -r; dx <= r; dx++)
                for (var dz = -r; dz <= r; dz++)
                    if (pass == 1)
                    {
                        if (world.GetBlock(x + dx, y + height + row, z + dz) == _leaves)
                            Vines(x + dx, y + height + row, z + dz, 25, 4);
                    }
                    else if (Math.Abs(dx) != r || Math.Abs(dz) != r || row != 0 && random.Next(2) == 0)
                        Leaf(x + dx, y + height + row, z + dz);
            }
        Dirt(x, y - 1, z);
        return true;
    }

    // --- Spruce ---

    private bool Spruce(int x, int y, int z)
    {
        var height = Next(6, 10);
        if (!Room(x, y, z, height))
            return false;
        var logs = height + Next(-2, 1);
        for (var i = 0; i < logs; i++)
            Log(x, y + i, z);
        int lower = y + Next(1, 3), top = y + logs + Next(0, 3), widest = Next(2, 4);
        int radius = random.Next(2), reach = 1, narrowest = 0;
        for (var ly = top; ly >= lower; ly--)
        {
            for (var dx = -radius; dx <= radius; dx++)
            for (var dz = -radius; dz <= radius; dz++)
                if (radius == 0 || Math.Abs(dx) != radius || Math.Abs(dz) != radius)
                    Leaf(x + dx, ly, z + dz);
            var next = Math.Min(reach + 1, widest);
            if (reach <= radius)
                (radius, narrowest, reach) = (narrowest, 1, next);
            else
                radius++;
        }
        Dirt(x, y - 1, z);
        return true;
    }

    // --- Big spruce and jungle trees, from four saplings ---

    private bool MegaRoom(int x, int y, int z, int height)
    {
        for (var dx = 0; dx < 2; dx++)
        for (var dz = 0; dz < 2; dz++)
            if (!Soil(world.GetBlock(x + dx, y - 1, z + dz)))
                return false;
        for (var i = 0; i <= height + 1; i++)
        {
            var r = i == 0 ? 1 : 2;
            for (var dx = -r; dx <= r; dx++)
            for (var dz = -r; dz <= r; dz++)
                if (!Passes(x + dx, y + i, z + dz))
                    return false;
        }
        return true;
    }

    // A round row of leaves around a trunk of that size.
    private void Row(int x, int y, int z, int r, int size)
    {
        bool In(int dx, int dz) => dx * dx + dz * dz <= r * r;
        for (var dx = -r; dx < size + r; dx++)
        for (var dz = -r; dz < size + r; dz++)
            if ((In(dx, dz) || In(dx - 1, dz - 1) || In(dx, dz - 1) || In(dx - 1, dz)) && Replaceable(x + dx, y, z + dz))
                Set(x + dx, y, z + dz, _leaves);
    }

    private void Trunk2(int x, int y, int z, int height, bool vines)
    {
        for (var i = 0; i < height; i++)
            for (var dx = 0; dx < 2; dx++)
            for (var dz = 0; dz < 2; dz++)
                if (Log(x + dx, y + i, z + dz) && vines)
                    Vines(x + dx, y + i, z + dz, 33.33, 1, dx == 0, dx == 1, dz == 0, dz == 1);
    }

    private bool MegaSpruce(int x, int y, int z)
    {
        var height = 13 + random.Next(3) + random.Next(15);
        if (!MegaRoom(x, y, z, height))
            return false;
        int crown = Next(13, 18), last = 0;
        for (var down = crown; down >= 0; down--)
        {
            var ly = y + height - down;
            var r = (int)Math.Floor((double)down / crown * 3.5);
            Row(x, ly, z, down >= 1 && r == last && ly % 2 == 0 ? r + 1 : r, 2);
            last = r;
        }
        Trunk2(x, y, z, height, vines: false);
        // Podzol under and around it.
        for (var dx = 0; dx < 2; dx++)
        for (var dz = 0; dz < 2; dz++)
            Set(x + dx, y - 1, z + dz, Blocks.ByName("podzol")!);
        foreach (var (cx, cz) in new[] { (x - 1, z - 1), (x + 2, z - 1), (x - 1, z + 2), (x + 2, z + 2) })
            Podzol(cx, y, cz);
        for (var i = 0; i < 5; i++)
            if (random.Next(64) is var n && (n % 8 is 0 or 7 || n is < 8 or >= 56))
                Podzol(x - 3 + n % 8, y, z - 3 + n / 8);
        return true;
    }

    private void Podzol(int x, int y, int z)
    {
        for (var dx = -2; dx <= 2; dx++)
        for (var dz = -2; dz <= 2; dz++)
        {
            if (Math.Abs(dx) == 2 && Math.Abs(dz) == 2)
                continue;
            for (var ly = y + 1; ly >= y - 4; ly--)
                if (world.GetBlock(x + dx, ly, z + dz)?.Name is "minecraft:grass_block" or "minecraft:dirt" or "minecraft:podzol")
                {
                    Set(x + dx, ly, z + dz, Blocks.ByName("podzol")!);
                    break;
                }
        }
    }

    private bool MegaJungle(int x, int y, int z)
    {
        var height = 10 + random.Next(3) + random.Next(20);
        if (!MegaRoom(x, y, z, height))
            return false;
        for (var row = 2; row >= 0; row--)
            Row(x, y + height - row, z, 3 + row, 2);
        for (var ly = y + height - Next(2, 6); ly > y + height / 2; ly -= Next(2, 6))
        {
            var angle = random.NextDouble() * 2 * Math.PI;
            int bx = x, bz = z;
            for (var b = 0; b < 5; b++)
            {
                (bx, bz) = (x + (int)(1.5 + Math.Cos(angle) * b), z + (int)(1.5 + Math.Sin(angle) * b));
                Log(bx, (int)(ly - 3 + b * 0.5), bz);
            }
            for (var row = Next(2, 4) - 1; row >= 0; row--)
                Row(bx, ly - row, bz, 1 + row, 1);
        }
        Trunk2(x, y, z, height, vines: true);
        for (var dx = 0; dx < 2; dx++)
        for (var dz = 0; dz < 2; dz++)
            Set(x + dx, y - 1, z + dz, Blocks.Dirt);
        return true;
    }

    // --- Acacia, dark oak, pale oak ---

    private void FlatCanopy(int x, int y, int z, int size, bool simplified)
    {
        for (var dx = -size; dx <= size; dx++)
        for (var dz = -size; dz <= size; dz++)
        {
            int ax = Math.Abs(dx), az = Math.Abs(dz);
            if (ax != size || az != size)
                Leaf(x + dx, y, z + dz);
            if (simplified ? ax < size && az < size : ax < size - 1 && az < size - 1 || ax == size - 1 && az == 0 || ax == 0 && az == size - 1)
                Leaf(x + dx, y + 1, z + dz);
        }
    }

    private bool Acacia(int x, int y, int z)
    {
        var height = 5 + random.Next(3) + random.Next(3);
        if (!Room(x, y, z, height))
            return false;
        Dirt(x, y - 1, z);
        int lean = random.Next(4), leanStart = height - Next(1, 5), steps = Next(1, 4), cx = x, cz = z, top = y;
        for (var i = 0; i < height; i++)
        {
            if (i >= leanStart && steps-- > 0)
                (cx, cz) = (cx + Directions[lean].X, cz + Directions[lean].Z);
            if (Log(cx, y + i, cz))
                top = y + i;
        }
        FlatCanopy(cx, top, cz, 3, simplified: false);
        var side = random.Next(4);
        if (side == lean)
            return true;
        int bx = x, by = top, bz = z, length = Next(1, 4);
        for (var i = leanStart - Next(1, 3); i < height && length > 0; i++, length--)
        {
            if (i < 1)
                continue;
            (bx, by, bz) = (bx + Directions[side].X, y + i, bz + Directions[side].Z);
            Log(bx, by, bz);
        }
        FlatCanopy(bx, by, bz, 2, simplified: true);
        return true;
    }

    private bool Roofed(int x, int y, int z)
    {
        var height = 6 + random.Next(3) + random.Next(2);
        if (!Room(x, y, z, height))
            return false;
        for (var dx = 0; dx < 2; dx++)
        for (var dz = 0; dz < 2; dz++)
            Dirt(x + dx, y - 1, z + dz);
        Trunk2(x, y, z, height, vines: false);
        var top = y + height - 1;
        void Slab(int dy, int r, Func<int, int, bool> cut)
        {
            for (var dx = -r; dx <= 1 + r; dx++)
            for (var dz = -r; dz <= 1 + r; dz++)
                if (!cut(Math.Max(Math.Max(-dx, dx - 1), 0), Math.Max(Math.Max(-dz, dz - 1), 0)) && Air(x + dx, top + dy, z + dz))
                    Set(x + dx, top + dy, z + dz, _leaves);
        }
        Slab(-1, 2, (_, _) => false);
        Slab(1, 2, (dx, dz) => dx + dz >= 3);
        Slab(0, 3, (dx, dz) => dx >= 3 && dz >= 3);
        if (random.Next(2) == 0)
            Slab(2, 0, (_, _) => false);
        for (var dx = -1; dx <= 2; dx++)
        for (var dz = -1; dz <= 2; dz++)
        {
            if (dx is 0 or 1 && dz is 0 or 1 || random.Next(3) != 0)
                continue;
            var length = Next(2, 5);
            for (var k = 0; k < length; k++)
                Log(x + dx, top - 1 - k, z + dz);
            FlatCanopy(x + dx, top - 1, z + dz, 2, simplified: true);
        }
        return true;
    }

    // --- Cherry ---

    private bool Cherry(int x, int y, int z)
    {
        var height = 7 + random.Next(2);
        if (!Room(x, y, z, height))
            return false;
        int shape = random.Next(3), direction = random.Next(4);
        int start = height - 1 - random.Next(3, 5), end = height - 5;
        if (start <= end)
            end++;
        var logs = shape switch { 0 => start + 1, 1 => Math.Max(start, end) + 1, _ => height };
        Dirt(x, y - 1, z);
        for (var i = 0; i < logs; i++)
            Log(x, y + i, z);
        var crowns = new List<(int X, int Y, int Z)>();
        if (shape == 2)
            crowns.Add((x, y + height, z));
        crowns.Add(CherryBranch(x, y, z, Directions[direction], height, start, logs));
        if (shape >= 1)
            crowns.Add(CherryBranch(x, y, z, Directions[(direction + 2) & 3], height, end, logs));
        foreach (var (cx, cy, cz) in crowns)
        {
            CherryLayer(cx, cy + 2, cz, 1, bottom: false);
            CherryLayer(cx, cy + 1, cz, 2, bottom: false);
            CherryLayer(cx, cy, cz, 3, bottom: false);
            CherryLayer(cx, cy - 1, cz, 3, bottom: true);
            HangCherry(cx, cy - 1, cz, 3);
            CherryLayer(cx, cy - 2, cz, 2, bottom: false);
            HangCherry(cx, cy - 2, cz, 2);
        }
        return true;
    }

    private (int, int, int) CherryBranch(int x, int y, int z, (int X, int Z) d, int height, int at, int logs)
    {
        var rise = height - 1 + random.Next(-1, 1);
        var isLong = at < logs - 1 || rise < at;
        var length = random.Next(2, 5) + (isLong ? 1 : 0);
        var axis = d.Z != 0 ? "z" : "x";
        int along = 0, cy = at;
        for (var i = 0; i < (isLong ? 2 : 1); i++)
            Log(x + d.X * ++along, y + cy, z + d.Z * along, axis);
        while (along != length || cy != rise)
        {
            int up = Math.Abs(rise - cy), side = Math.Abs(length - along);
            if (random.Next(up + side) < up)
                Log(x + d.X * along, y + (cy += Math.Sign(rise - cy)), z + d.Z * along);
            else
                Log(x + d.X * (along += Math.Sign(length - along)), y + cy, z + d.Z * along, axis);
        }
        return (x + d.X * length, y + rise + 1, z + d.Z * length);
    }

    private void CherryLayer(int x, int y, int z, int r, bool bottom)
    {
        for (var dx = -r; dx <= r; dx++)
        for (var dz = -r; dz <= r; dz++)
        {
            int ax = Math.Abs(dx), az = Math.Abs(dz);
            if (bottom && (ax == r || az == r) && Roll(25) || (ax == r && az == r || r >= 3 && ax + az > 2 * r - 2) && Roll(50))
                continue;
            Leaf(x + dx, y, z + dz);
        }
    }

    // Leaves hang one or two blocks below the edges of the crown.
    private void HangCherry(int x, int y, int z, int r)
    {
        for (var t = -r; t < r; t++)
            foreach (var (dx, dz) in new[] { (r, t), (-t, r), (-r, -t), (t, -r) })
                if (world.GetBlock(x + dx, y, z + dz) == _leaves && Roll(16.6666) && Leaf(x + dx, y - 1, z + dz) && Roll(33.3333))
                    Leaf(x + dx, y - 2, z + dz);
    }

    // --- Poplar ---

    private bool Poplar(int x, int y, int z)
    {
        var height = random.Next(7, 12);
        if (!Room(x, y, z, height))
            return false;
        for (var i = 0; i < height; i++)
            if (Log(x, y + i, z) && Roll(25))
                Mushroom(x, y + i, z);
        var offset = height - 4;
        var sides = Directions.ToArray();
        random.Shuffle(sides);
        foreach (var (dx, dz) in sides.Take(random.Next(1, 5)))
            Log(x + dx, y + offset - 1, z + dz, dz != 0 ? "z" : "x");

        int r = random.Next(12) switch { < 5 => 4, < 10 => 5, 10 => 6, _ => 7 }, h = random.Next(5, 7);
        var same = random.Next(2) == 0;
        bool Fuller(int dx, int dz) => same ? dx * dz > 0 : dx * dz < 0;
        void Layer(int dy, int radius)
        {
            var top = dy == h - 1 || dy == h - 2;
            for (var dx = -radius; dx <= radius; dx++)
            for (var dz = -radius; dz <= radius; dz++)
            {
                if (top && (Math.Abs(dx) == radius || Math.Abs(dz) == radius)
                    || Math.Abs(dx) + Math.Abs(dz) > radius + (Fuller(dx, dz) ? 1 : top ? -1 : 0) - (Roll(15) ? 1 : 0))
                    continue;
                int lx = x + dx, ly = y + offset + dy, lz = z + dz;
                if (AirOrLeaves(lx, ly, lz) || world.GetBlock(lx, ly, lz)?.Name == "minecraft:shelf_mushroom")
                    Set(lx, ly, lz, _leaves);
            }
        }
        Layer(h - 1, r - 2);
        Layer(h - 2, r - 1);
        Layer(h - 3, r - 1);
        for (var dy = h - 4; dy >= 1; dy--)
            Layer(dy, r);
        for (var d = -r; d <= r; d++) // a cross of logs through the widest layer
            if (r - Math.Abs(d) > 3)
            {
                Log(x + d, y + offset + h - 4, z, "x");
                Log(x, y + offset + h - 4, z + d, "z");
            }
        Layer(0, r - 1);
        Layer(-1, r < 5 ? r - 2 : 2);
        Dirt(x, y - 1, z);
        return true;
    }

    // A shelf mushroom on a free side of a log, never beside another one.
    private void Mushroom(int x, int y, int z)
    {
        (int X, int Z, string Facing)[] sides = [(0, -1, "north"), (1, 0, "east"), (0, 1, "south"), (-1, 0, "west")];
        random.Shuffle(sides);
        foreach (var (dx, dz, facing) in sides)
        {
            int mx = x + dx, mz = z + dz;
            if (!Air(mx, y, mz) || Enumerable.Range(0, 6).Any(f => Network.BedrockConnection.FaceOffset(f) is var o
                    && world.GetBlock(mx + o.X, y + o.Y, mz + o.Z)?.Name == "minecraft:shelf_mushroom"))
                continue;
            Set(mx, y, mz, Blocks.Get("shelf_mushroom", ("growth", 0), ("minecraft:cardinal_direction", facing)));
            return;
        }
    }

    // --- Mangrove and azalea ---

    // A cloud of leaves: that many tries around a point, denser in its middle.
    private void Cloud(int x, int y, int z, int radius, int height, int tries, Func<BlockType> leaves)
    {
        for (var i = 0; i < tries; i++)
        {
            int lx = x + random.Next(radius) - random.Next(radius), ly = y + random.Next(height) - random.Next(height), lz = z + random.Next(radius) - random.Next(radius);
            if (AirOrLeaves(lx, ly, lz))
                Set(lx, ly, lz, leaves());
        }
    }

    private bool Azalea(int x, int y, int z)
    {
        const int height = 5;
        for (var i = 0; i <= height; i++)
            if (!Passes(x, y + i, z))
                return false;
        var flowered = LeavesOf("azalea_leaves_flowered");
        Set(x, y - 1, z, Blocks.ByName("dirt_with_roots")!);
        for (var i = 0; i < height; i++)
            Log(x, y + i, z);
        var (dx, dz) = Directions[random.Next(4)]; // its top bends to one side
        var bend = random.Next(1, 3);
        for (var i = 1; i <= bend; i++)
            Log(x + dx * i, y + height - 1, z + dz * i, dz != 0 ? "z" : "x");
        for (var i = 0; i <= bend; i++)
            Cloud(x + dx * i, y + height, z + dz * i, 3, 2, 50, () => random.Next(4) == 0 ? flowered : _leaves);
        return true;
    }

    private bool Mangrove(int x, int y, int z)
    {
        bool Open(int ox, int oy, int oz) => Passes(ox, oy, oz) || Replaceable(ox, oy, oz);
        // The trunk stands on roots above the ground; 85 of 100 propagules give a tall tree.
        var tall = random.Next(100) < 85;
        var lift = tall ? random.Next(3, 8) : random.Next(1, 4);
        var height = tall ? 4 + random.Next(2) + random.Next(10) : 2 + random.Next(2) + random.Next(5);
        for (var i = 0; i <= lift + height; i++)
            if (!Open(x, y + i, z))
                return false;
        var foot = y + lift;
        var roots = Blocks.ByName("mangrove_roots")!;
        for (var ly = y; ly < foot; ly++)
            if (Replaceable(x, ly, z))
                Set(x, ly, z, roots);
        foreach (var (dx, dz) in Directions) // each root steps out, then goes down to the ground
        {
            int rx = x + dx, rz = z + dz, ry = foot - 1, steps = 0;
            for (var n = 0; n < 15 && ry > Chunk.MinY; n++)
            {
                if (world.GetBlock(rx, ry, rz)?.Name == "minecraft:mud")
                    Set(rx, ry, rz, Blocks.ByName("muddy_mangrove_roots")!);
                else if (Replaceable(rx, ry, rz))
                    Set(rx, ry, rz, roots);
                else
                    break;
                if (steps < 3 && random.Next(5) == 0)
                    (rx, rz, steps) = (rx + dx, rz + dz, steps + 1);
                else
                    ry--;
            }
        }
        var tips = new List<(int X, int Y, int Z)> { (x, foot + height, z) };
        for (var i = 0; i < height; i++)
        {
            Log(x, foot + i, z);
            if (i == 0 || i >= height - 1 || random.Next(2) != 0)
                continue;
            var (dx, dz) = Directions[random.Next(4)]; // a branch, going up as it goes out
            int length = 1 + random.Next(tall ? 6 : 4), b = 1;
            for (; b <= length && Log(x + dx * b, foot + i + b, z + dz * b); b++)
            {
            }
            tips.Add((x + dx * (b - 1), foot + i + b, z + dz * (b - 1)));
        }
        foreach (var (tx, ty, tz) in tips)
        {
            Cloud(tx, ty, tz, 3, 2, 70, () => _leaves);
            for (var i = 0; i < 10; i++) // propagules under one leaf in seven or so
            {
                int px = tx + random.Next(-2, 3), py = ty + random.Next(-2, 1), pz = tz + random.Next(-2, 3);
                if (random.Next(7) == 0 && Air(px, py, pz) && world.GetBlock(px, py + 1, pz) == _leaves)
                    Set(px, py, pz, Blocks.Get("mangrove_propagule", ("hanging", 1), ("propagule_stage", random.Next(5))));
            }
        }
        return true;
    }
}
