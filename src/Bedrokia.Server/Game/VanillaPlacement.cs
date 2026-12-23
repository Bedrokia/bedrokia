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

using System.Collections.Frozen;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Game;

/// <summary>
/// The states a block takes from what surrounds it when a player places it (vines, crystals, crafters, hanging signs,
/// cocoa...), where it may be placed, and the blocks that stack on click. Rules as Dragonfly's (MIT) block/*.go
/// UseOnBlock; those it lacks (hanging signs, crafter, crystals, dripstone) from vanilla.
/// </summary>
public static class VanillaPlacement
{
    private static readonly string[] Faces = ["down", "up", "north", "south", "west", "east"];
    private static readonly string[] Cardinals = ["south", "west", "north", "east"]; // index = BlockPlacement.Look

    // The Look index of a horizontal face, and back.
    private static int Direction(int face) => face switch { 3 => 0, 4 => 1, 2 => 2, _ => 3 };
    internal static int Face(int direction) => direction switch { 0 => 3, 1 => 4, 2 => 2, _ => 5 };

    private static string Short(BlockType block) => block.Name.StartsWith("minecraft:") ? block.Name["minecraft:".Length..] : block.Name;

    /// <summary>
    /// <paramref name="block"/>, as <see cref="BlockPlacement.Place"/> made it, turned for its place at (x, y, z), or null
    /// when it cannot be there (nothing holds it, or not the ground it grows on).
    /// </summary>
    public static BlockType? Orient(BlockType block, Func<int, int, int, BlockType?> get, int x, int y, int z, int face, float yaw, float pitch, bool sneaking)
    {
        if (!block.Name.StartsWith("minecraft:"))
            return block;
        var name = Short(block);
        var look = BlockPlacement.Look(yaw);
        var side = face >= 2;
        var (ox, oy, oz) = BedrockConnection.FaceOffset(face ^ 1);
        var clicked = get(x + ox, y + oy, z + oz);

        if (block.States.ContainsKey("minecraft:block_face"))
            block = BedrockConnection.With(block, "minecraft:block_face", Faces[face]);
        switch (name)
        {
            case "vine":
                if (!side || !Support.Holds(block, clicked))
                    return null;
                var had = get(x, y, z) is { Name: "minecraft:vine" } vine ? Convert.ToInt32(vine.States["vine_direction_bits"]) : 0;
                var bits = had | 1 << Direction(face ^ 1);
                return bits == had ? null : BedrockConnection.With(block, "vine_direction_bits", bits);
            case "crafter":
                return BedrockConnection.With(block, "orientation", pitch > 45 ? "up_" + Cardinals[look]
                    : pitch < -45 ? "down_" + Cardinals[(look + 2) & 3] : Cardinals[(look + 2) & 3] + "_up");
            case "frame" or "glow_frame":
                block = BedrockConnection.With(block, "facing_direction", face);
                break;
            case "end_rod":
                // Sideways the state is the opposite of where it points; on a rod pointing the same way it turns around.
                var points = clicked?.Name == block.Name && Turned(Convert.ToInt32(clicked.States["facing_direction"])) == face ? face ^ 1 : face;
                return BedrockConnection.With(block, "facing_direction", Turned(points));
            case "grindstone" when side:
                block = BedrockConnection.With(block, "direction", Direction(face));
                break;
            case "cocoa":
                if (!side || clicked is null || !clicked.Name.Contains("jungle_") || !(clicked.Name.EndsWith("_log") || clicked.Name.EndsWith("_wood")))
                    return null;
                return BedrockConnection.With(block, "direction", Direction(face ^ 1));
            case "shelf_mushroom":
                if (!side)
                    return null;
                block = BedrockConnection.With(block, "minecraft:cardinal_direction", Cardinals[Direction(face)]);
                break;
            case "sea_pickle":
                block = BedrockConnection.With(block, "dead_bit", (byte)(get(x, y, z)?.Name is "minecraft:water" or "minecraft:flowing_water" ? 0 : 1));
                break;
            case "pointed_dripstone" or "sulfur_spike" or "icicle" or "lantern" or "soul_lantern":
            case var n when n.EndsWith("copper_lantern"):
                // On a side: standing if it can, else hanging.
                if (Support.Unsupported(get, x, y, z, block))
                    block = BedrockConnection.With(block, "hanging", (byte)(Convert.ToInt32(block.States["hanging"]) ^ 1));
                break;
            case var n when n.EndsWith("_hanging_sign"):
                block = HangingSign(block, get(x, y + 1, z), face, look, yaw, sneaking);
                break;
            // A torch clicked on something that cannot hold it stands on the ground, or takes another wall.
            case var n when n.EndsWith("torch") || n.StartsWith("colored_torch"):
                foreach (var held in new[] { block.States["torch_facing_direction"], "top", "south", "west", "north", "east" })
                    if (BedrockConnection.With(block, "torch_facing_direction", held) is var torch && !Support.Unsupported(get, x, y, z, torch))
                        return torch;
                return null;
        }
        return Support.Unsupported(get, x, y, z, block) || !GrowsOn(name, get(x, y - 1, z)) ? null : block;
    }

    private static int Turned(int facing) => facing < 2 ? facing : facing ^ 1;

    // Under a block: straight chains facing the player, or from one point (any of 16 turns) under a thin block or when
    // sneaking. On a wall: across it, the front towards the player.
    private static BlockType HangingSign(BlockType sign, BlockType? above, int face, int look, float yaw, bool sneaking)
    {
        var facing = Face((look + 2) & 3);
        if (face >= 2)
        {
            var radians = yaw * Math.PI / 180;
            facing = face >= 4 ? (Math.Cos(radians) > 0 ? 2 : 3) : -Math.Sin(radians) > 0 ? 4 : 5;
        }
        var attached = face < 2 && (sneaking || !Redstone.Conducts(above) && above?.Name != sign.Name);
        sign = BedrockConnection.With(sign, "facing_direction", facing);
        sign = BedrockConnection.With(sign, "hanging", (byte)(face < 2 ? 1 : 0));
        return BedrockConnection.With(sign, "attached_bit", (byte)(attached ? 1 : 0));
    }

    private static readonly FrozenSet<string> Dirt = new[]
    {
        "grass_block", "dirt", "coarse_dirt", "dirt_with_roots", "podzol", "mycelium", "farmland", "mud", "muddy_mangrove_roots", "moss_block", "pale_moss_block",
    }.ToFrozenSet();

    // What grows on dirt and its kind only.
    private static readonly FrozenSet<string> OnDirt = new[]
    {
        "short_grass", "tall_grass", "fern", "large_fern", "dandelion", "golden_dandelion", "poppy", "blue_orchid", "allium", "azure_bluet",
        "red_tulip", "orange_tulip", "white_tulip", "pink_tulip", "oxeye_daisy", "cornflower", "lily_of_the_valley", "torchflower", "pitcher_plant",
        "sunflower", "lilac", "rose_bush", "peony", "pink_petals", "wildflowers", "bush", "firefly_bush", "open_eyeblossom", "closed_eyeblossom",
        "sweet_berry_bush",
    }.ToFrozenSet();

    /// <summary>True unless <paramref name="plant"/> needs other ground than <paramref name="below"/> to be planted.</summary>
    public static bool GrowsOn(string plant, BlockType? below)
    {
        if (below is null)
            return true;
        var ground = Short(below);
        var dirt = Dirt.Contains(ground);
        return plant switch
        {
            _ when OnDirt.Contains(plant) || plant.EndsWith("_sapling") && plant != "bamboo_sapling" => dirt,
            "azalea" or "flowering_azalea" or "mangrove_propagule" => dirt || ground == "clay",
            "wither_rose" => dirt || ground is "netherrack" or "soul_sand" or "soul_soil",
            "crimson_fungus" or "warped_fungus" or "crimson_roots" or "warped_roots" or "nether_sprouts" =>
                dirt || ground is "crimson_nylium" or "warped_nylium" or "soul_soil",
            "nether_wart" => ground == "soul_sand",
            "deadbush" or "short_dry_grass" or "tall_dry_grass" => dirt || ground is "sand" or "red_sand" or "suspicious_sand" or "hardened_clay"
                || ground.EndsWith("_terracotta") && !ground.Contains("glazed"),
            "bamboo" or "bamboo_sapling" => dirt || ground is "bamboo" or "bamboo_sapling" or "sand" or "red_sand" or "gravel" or "suspicious_sand" or "suspicious_gravel",
            _ => true,
        };
    }

    private static readonly string[] Eggs = ["one_egg", "two_egg", "three_egg", "four_egg"];

    /// <summary>How many candles, pickles, petals or eggs the block holds (1 for any other).</summary>
    public static int Pieces(BlockType block) =>
        block.States.TryGetValue("turtle_egg_count", out var eggs) ? Array.IndexOf(Eggs, eggs) + 1 : PiecesKey(block) is { } key ? Convert.ToInt32(block.States[key]) + 1 : 1;

    /// <summary>The block with one more piece in it, or null when it is full or does not stack.</summary>
    public static BlockType? OneMore(BlockType block)
    {
        var pieces = Pieces(block);
        if (pieces >= 4)
            return null;
        return block.States.ContainsKey("turtle_egg_count") ? BedrockConnection.With(block, "turtle_egg_count", Eggs[pieces])
            : PiecesKey(block) is { } key ? BedrockConnection.With(block, key, pieces) : null;
    }

    private static string? PiecesKey(BlockType block) => !block.Name.StartsWith("minecraft:") ? null
        : block.States.ContainsKey("candles") ? "candles"
        : block.States.ContainsKey("cluster_count") ? "cluster_count"
        : block.Name is "minecraft:pink_petals" or "minecraft:wildflowers" or "minecraft:leaf_litter" ? "growth" : null;
}
