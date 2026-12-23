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
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server;

/// <summary>
/// Growth of the plants that are not field crops: berries, cocoa, bamboo, kelp, vines, chorus, amethyst, propagules,
/// azaleas and moss. Bamboo, kelp and vines from Dragonfly (MIT) block/bamboo.go, kelp.go and vine.go; the other
/// rates from the Minecraft wiki.
/// </summary>
/// <remarks>ponytail: no light engine, so the light conditions of vanilla are not checked.</remarks>
public sealed partial class BedrokiaServer
{
    private static readonly (int X, int Z)[] Horizontal = [(0, 1), (-1, 0), (0, -1), (1, 0)]; // south, west, north, east: Bedrock's direction order

    private static readonly int[] PitcherStages = [0, 1, 3, 5, 7]; // Java's five ages on Bedrock's growth 0 to 7

    /// <summary>Does <see cref="GrowPlant"/> do something to this block (short name) on a random tick?</summary>
    private static bool Grows(string name) => name is "sweet_berry_bush" or "cocoa" or "bamboo" or "bamboo_sapling" or "kelp" or "vine"
        or "twisting_vines" or "weeping_vines" or "chorus_flower" or "torchflower_crop" or "pitcher_crop" or "budding_amethyst"
        or "mangrove_propagule" || name.StartsWith("cave_vines");

    private static int State(BlockType block, string key) => Convert.ToInt32(block.States.GetValueOrDefault(key, 0));

    private static string Short(BlockType? block) => block is null ? "" : block.Name.StartsWith("minecraft:") ? block.Name["minecraft:".Length..] : block.Name;

    /// <summary>A whole cube, which vines, cocoa and hanging plants can hold to.</summary>
    internal static bool FullBlock(BlockType? block) => Redstone.Conducts(block) || block is not null && (block.Name.Contains("leaves") || block.Name.EndsWith("glass"));

    /// <summary>Puts a grown block in place, unless a plugin refuses it.</summary>
    private bool GrowInto(World world, int x, int y, int z, BlockType grown, bool boneMeal = false)
    {
        if (world.GetBlock(x, y, z) is not { } old || y > Chunk.MaxY)
            return false;
        if (Events.HasBlockGrow)
        {
            var ev = new BlockGrowEvent(new BlockPos(x, y, z), old, grown, boneMeal);
            if (!Events.OnBlockGrow(ev))
                return false;
            grown = ev.NewBlock;
        }
        SetBlockAndUpdate(x, y, z, grown, world);
        return true;
    }

    /// <summary>A growth step of a plant of this file, or bone meal on it; null when <paramref name="name"/> is not one of them.</summary>
    private bool? GrowPlant(World world, int x, int y, int z, BlockType block, string name, bool boneMeal)
    {
        switch (name)
        {
            case "sweet_berry_bush":
                if (State(block, "growth") >= 3)
                {
                    if (boneMeal)
                        DropItem(ItemStack.Of("sweet_berries")!, x + 0.5f, y + 0.5f, z + 0.5f, world: world); // Bedrock: a grown bush gives a berry
                    return boneMeal;
                }
                return (boneMeal || _blockRandom.Next(5) == 0)
                       && GrowInto(world, x, y, z, block.WithState("growth", State(block, "growth") + 1), boneMeal);
            case "cocoa":
                return State(block, "age") < 2 && (boneMeal || _blockRandom.Next(5) == 0)
                       && GrowInto(world, x, y, z, block.WithState("age", State(block, "age") + 1), boneMeal);
            case "torchflower_crop": // Java's ages 0 and 1 are growth 0 and 4, then the flower
                if (!boneMeal && _blockRandom.Next(9) >= 2) // two thirds of a crop's chance
                    return false;
                return GrowInto(world, x, y, z, State(block, "growth") < 4 ? block.WithState("growth", 4) : Blocks.ByName("torchflower")!, boneMeal);
            case "pitcher_crop":
                return (boneMeal || _blockRandom.Next(3) == 0) && GrowPitcher(world, x, y, z, block, boneMeal);
            case "bamboo_sapling":
                return (boneMeal || _blockRandom.Next(3) == 0) && world.GetBlock(x, y + 1, z) is { IsAir: true }
                       && GrowInto(world, x, y + 1, z, Bamboo(false, "small_leaves"), boneMeal) && Put(world, x, y, z, Bamboo(false, "no_leaves"));
            case "bamboo":
                while (boneMeal && world.GetBlock(x, y + 1, z)?.Name == block.Name)
                    y++;
                return (boneMeal || _blockRandom.Next(3) == 0) && GrowBamboo(world, x, y, z, boneMeal ? 1 + _blockRandom.Next(2) : 1, BambooHeight(x, z));
            case "kelp":
                while (boneMeal && world.GetBlock(x, y + 1, z)?.Name == block.Name)
                    y++;
                var age = State(world.GetBlock(x, y, z)!, "kelp_age");
                if (age >= 25 || !boneMeal && _blockRandom.Next(100) >= 14 || !IsWater(world.GetBlock(x, y + 1, z))
                    || !GrowInto(world, x, y + 1, z, block.WithState("kelp_age", age + 1), boneMeal))
                    return false;
                SetWaterlogged(world, x, y + 1, z, true);
                return true;
            case "twisting_vines":
                return GrowTip(world, x, y, z, block, "twisting_vines_age", 1, boneMeal);
            case "weeping_vines":
                return GrowTip(world, x, y, z, block, "weeping_vines_age", -1, boneMeal);
            case "cave_vines" or "cave_vines_body_with_berries" or "cave_vines_head_with_berries":
                return GrowCaveVine(world, x, y, z, block, boneMeal);
            case "vine" when !boneMeal:
                SpreadVine(world, x, y, z, State(block, "vine_direction_bits"));
                return true;
            case "chorus_flower" when !boneMeal:
                GrowChorus(world, x, y, z, State(block, "age"));
                return true;
            case "budding_amethyst" when !boneMeal:
                return _blockRandom.Next(5) == 0 && GrowAmethyst(world, x, y, z);
            case "mangrove_propagule" when State(block, "hanging") == 1:
                return State(block, "propagule_stage") < 4
                       && GrowInto(world, x, y, z, block.WithState("propagule_stage", State(block, "propagule_stage") + 1), boneMeal);
            case "mangrove_propagule" or "azalea" or "flowering_azalea":
                if (boneMeal ? _blockRandom.Next(100) < 45 : name == "mangrove_propagule" && _blockRandom.Next(7) == 0)
                    GrowSapling(world, x, y, z, block, name);
                return boneMeal; // used up even when the tree does not grow yet
            case "mangrove_leaves" when boneMeal && world.GetBlock(x, y - 1, z) is { IsAir: true }:
                return GrowInto(world, x, y - 1, z, Blocks.Get("mangrove_propagule", ("hanging", 1), ("propagule_stage", 0)), boneMeal);
            case "moss_block" or "pale_moss_block" when boneMeal:
                return world.GetBlock(x, y + 1, z) is { IsAir: true } && SpreadMoss(world, x, y, z, pale: name == "pale_moss_block");
            default:
                return null;
        }
    }

    private bool Put(World world, int x, int y, int z, BlockType block)
    {
        SetBlockAndUpdate(x, y, z, block, world);
        return true;
    }

    private static bool IsWater(BlockType? block) => block?.Name is "minecraft:water" or "minecraft:flowing_water";

    private bool GrowPitcher(World world, int x, int y, int z, BlockType block, bool boneMeal)
    {
        if (State(block, "upper_block_bit") == 1)
        {
            y--;
            if (world.GetBlock(x, y, z) is not { } lower || lower.Name != block.Name)
                return false;
            block = lower;
        }
        var stage = Array.FindIndex(PitcherStages, s => s > State(block, "growth"));
        if (stage < 0)
            return false;
        var above = world.GetBlock(x, y + 1, z);
        if (stage >= 3 && above?.Name != block.Name && above is not { IsAir: true }) // two blocks high from its fourth stage
            return false;
        var grown = block.WithState("growth", PitcherStages[stage]);
        if (!GrowInto(world, x, y, z, grown, boneMeal))
            return false;
        if (stage >= 3)
            SetBlockAndUpdate(x, y + 1, z, grown.WithState("upper_block_bit", 1), world);
        return true;
    }

    // --- Bamboo ---

    internal static BlockType Bamboo(bool thick, string leaves) =>
        Blocks.Get("bamboo", ("age_bit", 0), ("bamboo_leaf_size", leaves), ("bamboo_stalk_thickness", thick ? "thick" : "thin"));

    // 12 to 16 blocks, always the same at the same place.
    internal static int BambooHeight(int x, int z)
    {
        unchecked
        {
            var seed = 3129871u * (uint)x ^ 116129781u * (uint)z;
            seed *= 42317861u * seed + 11u;
            return 12 + (int)(seed >> 24) % 5;
        }
    }

    /// <summary>Grows the bamboo whose top is at (x, y, z); the leaves climb with it.</summary>
    internal bool GrowBamboo(World world, int x, int y, int z, int amount, int maxHeight)
    {
        var height = 1;
        while (world.GetBlock(x, y - height, z)?.Name == "minecraft:bamboo")
            if (++height >= maxHeight)
                return false;
        var grown = 0;
        for (; grown < amount && height < maxHeight; grown++)
        {
            if (world.GetBlock(x, y + 1, z) is not { IsAir: true } || world.GetBlock(x, y, z) is not { Name: "minecraft:bamboo" } top)
                break;
            height++;
            var thick = height >= 4 || top.States["bamboo_stalk_thickness"] is "thick";
            string[] leaves = height switch
            {
                2 => ["small_leaves"],
                3 => ["small_leaves", "small_leaves"],
                4 => ["large_leaves", "small_leaves", "no_leaves", "no_leaves"],
                _ => ["large_leaves", "large_leaves", "small_leaves", "no_leaves"],
            };
            if (!GrowInto(world, x, y + 1, z, Bamboo(thick, leaves[0])))
                break;
            for (var i = 1; i < leaves.Length; i++)
                SetBlockAndUpdate(x, y + 1 - i, z, Bamboo(thick, leaves[i]), world);
            y++;
        }
        return grown > 0;
    }

    // --- Hanging and climbing vines ---

    // Weeping vines grow down, twisting vines up: one time in ten from their tip, until its age is 25.
    private bool GrowTip(World world, int x, int y, int z, BlockType block, string key, int up, bool boneMeal)
    {
        while (boneMeal && world.GetBlock(x, y + up, z)?.Name == block.Name)
            y += up;
        var age = State(world.GetBlock(x, y, z)!, key);
        if (!boneMeal && (age >= 25 || _blockRandom.Next(10) != 0))
            return false;
        var grown = false;
        // Bone meal: one block for sure, the next ones ever less likely.
        for (var chance = 1.0; _blockRandom.NextDouble() < chance; chance = boneMeal ? chance * 0.826 : 0)
        {
            y += up;
            age = Math.Min(25, age + 1);
            if (world.GetBlock(x, y, z) is not { IsAir: true } || !GrowInto(world, x, y, z, block.WithState(key, age), boneMeal))
                break;
            grown = true;
        }
        return grown;
    }

    private static bool IsCaveVine(BlockType? block) => block?.Name.StartsWith("minecraft:cave_vines") == true;

    private static bool HasBerries(BlockType block) => block.Name.EndsWith("_with_berries");

    /// <summary>A cave vine with or without berries; its lowest block (the head) has a name of its own when it carries some.</summary>
    internal static BlockType CaveVine(bool head, bool berries, int age) =>
        Blocks.Get(!berries ? "cave_vines" : head ? "cave_vines_head_with_berries" : "cave_vines_body_with_berries", ("growing_plant_age", age));

    private bool GrowCaveVine(World world, int x, int y, int z, BlockType block, bool boneMeal)
    {
        var below = world.GetBlock(x, y - 1, z);
        var head = !IsCaveVine(below);
        var age = State(block, "growing_plant_age");
        if (boneMeal)
            return !HasBerries(block) && GrowInto(world, x, y, z, CaveVine(head, true, age), boneMeal);
        if (!head || age >= 25 || _blockRandom.Next(10) != 0 || below is not { IsAir: true }
            || !GrowInto(world, x, y - 1, z, CaveVine(true, _blockRandom.NextDouble() < 0.11, age + 1)))
            return false;
        if (HasBerries(block))
            SetBlockAndUpdate(x, y, z, CaveVine(false, true, age), world);
        return true;
    }

    private void SpreadVine(World world, int x, int y, int z, int sides)
    {
        if (_blockRandom.Next(4) != 0)
            return;
        BlockType Vine(int bits) => Blocks.Get("vine", ("vine_direction_bits", bits));
        bool Holds(int bx, int by, int bz) => FullBlock(world.GetBlock(bx, by, bz));
        bool Air(int bx, int by, int bz) => world.GetBlock(bx, by, bz) is { IsAir: true };
        void Spread(int bx, int by, int bz, BlockType vine)
        {
            if (Events.HasBlockSpread)
            {
                var ev = new BlockSpreadEvent(new BlockPos(x, y, z), new BlockPos(bx, by, bz), vine);
                if (!Events.OnBlockSpread(ev))
                    return;
                vine = ev.NewBlock;
            }
            SetBlockAndUpdate(bx, by, bz, vine, world);
        }

        var pick = _blockRandom.Next(6); // 0 to 3 the sides, 4 up, 5 down
        if (pick < 4 && (sides & 1 << pick) == 0)
        {
            if (CrowdedVines(world, x, y, z))
                return;
            var (dx, dz) = Horizontal[pick];
            int sx = x + dx, sz = z + dz;
            if (!Air(sx, y, sz))
            {
                if (Holds(sx, y, sz))
                    Spread(x, y, z, Vine(sides | 1 << pick));
                return;
            }
            int[] turns = [(pick + 1) & 3, (pick + 3) & 3]; // right, left
            foreach (var turn in turns)
                if ((sides & 1 << turn) != 0 && Holds(sx + Horizontal[turn].X, y, sz + Horizontal[turn].Z))
                {
                    Spread(sx, y, sz, Vine(1 << turn));
                    return;
                }
            foreach (var turn in turns) // around the corner of the block it hangs on
            {
                var (tx, tz) = Horizontal[turn];
                if ((sides & 1 << turn) == 0 || !Air(sx + tx, y, sz + tz) || !Holds(x + tx, y, z + tz))
                    continue;
                Spread(sx + tx, y, sz + tz, Vine(1 << ((pick + 2) & 3)));
                return;
            }
            return;
        }
        if (pick == 4 && y < Chunk.MaxY && Air(x, y + 1, z))
        {
            if (CrowdedVines(world, x, y, z))
                return;
            var up = 0;
            for (var d = 0; d < 4; d++)
                if ((sides & 1 << d) != 0 && _blockRandom.Next(2) == 0 && Holds(x + Horizontal[d].X, y + 1, z + Horizontal[d].Z))
                    up |= 1 << d;
            if (up != 0)
                Spread(x, y + 1, z, Vine(up));
            return;
        }
        if (y <= Chunk.MinY || world.GetBlock(x, y - 1, z) is not { } below || !below.IsAir && below.Name != "minecraft:vine")
            return;
        var had = below.IsAir ? 0 : State(below, "vine_direction_bits");
        var down = had | sides & _blockRandom.Next(16);
        if (down != had)
            Spread(x, y - 1, z, Vine(down));
    }

    // Vines do not spread sideways or up with four others in the 9 x 9 x 3 blocks around.
    private static bool CrowdedVines(World world, int x, int y, int z)
    {
        var count = 0;
        for (var dx = -4; dx <= 4; dx++)
        for (var dz = -4; dz <= 4; dz++)
        for (var dy = -1; dy <= 1; dy++)
            if (world.GetBlock(x + dx, y + dy, z + dz)?.Name == "minecraft:vine" && ++count >= 5)
                return true;
        return false;
    }

    // --- Chorus: the flower climbs, then branches out, and dies at age 5 (rules from the Minecraft wiki) ---

    private void GrowChorus(World world, int x, int y, int z, int age)
    {
        bool Air(int bx, int by, int bz) => world.GetBlock(bx, by, bz) is { IsAir: true };
        bool Free(int bx, int by, int bz, int except) =>
            Enumerable.Range(0, 4).All(d => d == except || Air(bx + Horizontal[d].X, by, bz + Horizontal[d].Z));
        BlockType Flower(int a) => Blocks.Get("chorus_flower", ("age", a));

        if (age >= 5 || y >= Chunk.MaxY || !Air(x, y + 1, z))
            return;
        var stem = 0;
        while (stem < 5 && world.GetBlock(x, y - 1 - stem, z)?.Name == "minecraft:chorus_plant")
            stem++;
        var below = world.GetBlock(x, y - 1 - stem, z);
        var rooted = below?.Name == "minecraft:end_stone";
        var climbs = stem == 0 ? rooted || below is { IsAir: true } : stem < 2 || stem <= _blockRandom.Next(rooted ? 5 : 4);
        if (climbs && Free(x, y + 1, z, -1) && Air(x, y + 2, z))
        {
            if (!GrowInto(world, x, y + 1, z, Flower(age)))
                return;
            SetBlockAndUpdate(x, y, z, Blocks.ByName("chorus_plant")!, world);
            PlaySound("block.chorusflower.grow", x + 0.5, y + 1.5, z + 0.5, world);
            return;
        }
        var branched = false;
        if (age < 4)
            for (var tries = _blockRandom.Next(4) + (rooted && stem > 0 ? 1 : 0); tries > 0; tries--)
            {
                var d = _blockRandom.Next(4);
                int bx = x + Horizontal[d].X, bz = z + Horizontal[d].Z;
                if (!Air(bx, y, bz) || !Air(bx, y - 1, bz) || !Free(bx, y, bz, (d + 2) & 3) || !GrowInto(world, bx, y, bz, Flower(age + 1)))
                    continue;
                branched = true;
                PlaySound("block.chorusflower.grow", bx + 0.5, y + 0.5, bz + 0.5, world);
            }
        SetBlockAndUpdate(x, y, z, branched ? Blocks.ByName("chorus_plant")! : Flower(5), world);
        if (!branched)
            PlaySound("block.chorusflower.death", x + 0.5, y + 0.5, z + 0.5, world);
    }

    private static readonly string[] FaceNames = ["down", "up", "north", "south", "west", "east"];

    /// <summary>A chorus plant joined to the plants, the flowers and the end stone it touches.</summary>
    private static BlockType ShapeChorus(World world, int x, int y, int z, BlockType block)
    {
        for (var face = 0; face < 6; face++)
        {
            var (dx, dy, dz) = Network.BedrockConnection.FaceOffset(face);
            var near = world.GetBlock(x + dx, y + dy, z + dz)?.Name;
            block = block.WithState("minecraft:connection_" + FaceNames[face],
                near is "minecraft:chorus_plant" or "minecraft:chorus_flower" || face == 0 && near == "minecraft:end_stone" ? 1 : 0);
        }
        return block;
    }

    // ponytail: a bud does not grow into water, vanilla waterlogs it.
    private bool GrowAmethyst(World world, int x, int y, int z)
    {
        var face = _blockRandom.Next(6);
        var (dx, dy, dz) = Network.BedrockConnection.FaceOffset(face);
        if (world.GetBlock(x + dx, y + dy, z + dz) is not { } bud)
            return false;
        var next = bud.IsAir ? "small_amethyst_bud"
            : bud.States.GetValueOrDefault("minecraft:block_face") as string != FaceNames[face] ? null
            : Short(bud) switch
            {
                "small_amethyst_bud" => "medium_amethyst_bud", "medium_amethyst_bud" => "large_amethyst_bud", "large_amethyst_bud" => "amethyst_cluster", _ => null,
            };
        return next is not null && GrowInto(world, x + dx, y + dy, z + dz, Blocks.Get(next, ("minecraft:block_face", FaceNames[face])));
    }

    // --- Moss: bone meal turns the ground around into moss and plants on it (weights from the Minecraft wiki) ---

    private bool SpreadMoss(World world, int x, int y, int z, bool pale)
    {
        var moss = Blocks.ByName(pale ? "pale_moss_block" : "moss_block")!;
        int rx = 2 + _blockRandom.Next(2), rz = 2 + _blockRandom.Next(2); // 5 or 7 blocks wide, its edge ragged and its corners cut
        for (var dx = -rx; dx <= rx; dx++)
        for (var dz = -rz; dz <= rz; dz++)
        {
            bool edgeX = Math.Abs(dx) == rx, edgeZ = Math.Abs(dz) == rz;
            if (edgeX && edgeZ || (edgeX || edgeZ) && _blockRandom.Next(4) != 0)
                continue;
            var gy = y + 1; // the ground of this column, at most 5 blocks up or down
            for (var i = 0; i < 5 && world.GetBlock(x + dx, gy, z + dz) is { IsAir: false }; i++)
                gy++;
            for (var i = 0; i < 5 && world.GetBlock(x + dx, gy - 1, z + dz) is { IsAir: true }; i++)
                gy--;
            if (world.GetBlock(x + dx, gy, z + dz) is not { IsAir: true } || world.GetBlock(x + dx, gy - 1, z + dz) is not { } ground
                || ground != moss && (!MossReplaces(Short(ground)) || !GrowInto(world, x + dx, gy - 1, z + dz, moss, true)))
                continue;
            if (_blockRandom.Next(10) < (pale ? 3 : 6) && MossPlant(pale) is { } plant)
                SetBlockAndUpdate(x + dx, gy, z + dz, plant, world);
        }
        return true;
    }

    private static bool MossReplaces(string name) => name is "stone" or "granite" or "diorite" or "andesite" or "tuff" or "deepslate" or "dirt"
        or "grass_block" or "podzol" or "coarse_dirt" or "mycelium" or "dirt_with_roots" or "mud" or "muddy_mangrove_roots" or "moss_block" or "pale_moss_block";

    private BlockType? MossPlant(bool pale)
    {
        // ponytail: no tall grass (it takes two blocks), short grass instead.
        if (pale)
            return _blockRandom.Next(60) < 25 ? Blocks.ByName("pale_moss_carpet") : Blocks.ShortGrass;
        return _blockRandom.Next(96) switch
        {
            < 4 => Blocks.ByName("flowering_azalea"), < 11 => Blocks.ByName("azalea"), < 36 => Blocks.ByName("moss_carpet"), _ => Blocks.ShortGrass,
        };
    }
}
