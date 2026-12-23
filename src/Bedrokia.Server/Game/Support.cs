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

namespace Bedrokia.Server.Game;

/// <summary>
/// Blocks that stand on the block under them and break when it goes: plants, crops, sugar cane and cactus columns,
/// bamboo, kelp, snow layers, carpets, rails, torches on the ground, the top half of doors and tall plants.
/// </summary>
public static class Support
{
    private static readonly FrozenSet<string> OnGround = new[]
    {
        "short_grass", "tall_grass", "fern", "large_fern", "deadbush", "dandelion", "poppy", "blue_orchid", "allium", "azure_bluet",
        "red_tulip", "orange_tulip", "white_tulip", "pink_tulip", "oxeye_daisy", "cornflower", "lily_of_the_valley", "wither_rose",
        "torchflower", "pitcher_plant", "sunflower", "lilac", "rose_bush", "peony", "wheat", "carrots", "potatoes", "beetroot",
        "pumpkin_stem", "melon_stem", "nether_wart", "sweet_berry_bush", "brown_mushroom", "red_mushroom", "crimson_fungus",
        "warped_fungus", "crimson_roots", "warped_roots", "nether_sprouts", "snow_layer", "rail", "golden_rail", "detector_rail",
        "activator_rail", "redstone_wire", "torch", "soul_torch", "redstone_torch", "unlit_redstone_torch", "copper_torch", "lever",
        "unpowered_repeater", "powered_repeater", "unpowered_comparator", "powered_comparator",
        "flower_pot", "sea_pickle", "pink_petals", "wildflowers", "leaf_litter", "short_dry_grass", "tall_dry_grass", "bush",
        "firefly_bush", "cactus_flower", "frog_spawn", "waterlily", "golden_dandelion", "open_eyeblossom", "closed_eyeblossom", "red_shrub",
        "azalea", "flowering_azalea", "mangrove_propagule", "small_dripleaf_block", "bamboo_sapling",
    }.ToFrozenSet();

    // Columns: each block stands on another of its kind or on the ground it grows on.
    private static readonly FrozenDictionary<string, string[]> Columns = new Dictionary<string, string[]>
    {
        ["reeds"] = ["reeds", "grass_block", "dirt", "coarse_dirt", "podzol", "mycelium", "sand", "red_sand", "mud", "moss_block", "pale_moss_block", "dirt_with_roots", "muddy_mangrove_roots", "suspicious_sand"],
        ["cactus"] = ["cactus", "sand", "red_sand", "suspicious_sand"],
        ["bamboo"] = ["bamboo"], // or any solid block
        ["kelp"] = ["kelp"], // or any solid block
        ["twisting_vines"] = ["twisting_vines"],
        ["big_dripleaf"] = ["big_dripleaf"],
    }.ToFrozenDictionary();

    private static string Short(BlockType block) => block.Name.StartsWith("minecraft:") ? block.Name["minecraft:".Length..] : block.Name;

    /// <summary>The side (Bedrock face) a block is held from: torches, levers, buttons, ladders, signs, lanterns, crystals...; -1 for any other block.</summary>
    public static int HeldFrom(BlockType block)
    {
        if (block.States.GetValueOrDefault("torch_facing_direction") is string torch)
            return torch switch { "north" => 2, "south" => 3, "west" => 4, "east" => 5, _ => -1 };
        if (block.States.GetValueOrDefault("lever_direction") is string lever) // the way it sticks out
            return lever switch { "north" => 3, "south" => 2, "west" => 5, "east" => 4, _ => lever.StartsWith("down_") ? 1 : -1 };
        if (block.Name.EndsWith("_button"))
            return Convert.ToInt32(block.States["facing_direction"]) ^ 1;
        if (block.Name == "minecraft:tripwire_hook")
            return Convert.ToInt32(block.States["direction"]) switch { 0 => 2, 1 => 5, 2 => 3, _ => 4 };
        if (!block.Name.StartsWith("minecraft:"))
            return -1;
        int State(string key) => Convert.ToInt32(block.States.GetValueOrDefault(key, 0));
        var name = Short(block);
        if (name is "ladder" or "wall_banner" || name.EndsWith("wall_sign"))
            return State("facing_direction") is >= 2 and var facing ? facing ^ 1 : -1;
        if (name is "frame" or "glow_frame")
            return State("facing_direction") ^ 1;
        if (name.EndsWith("hanging_sign"))
            return State("hanging") != 0 ? 1 : -1; // on a wall it stays by itself
        if (block.States.GetValueOrDefault("minecraft:block_face") is string points) // amethyst, ice crystals
            return points switch { "down" => 1, "up" => 0, "north" => 3, "south" => 2, "west" => 5, _ => 4 };
        if (name.EndsWith("lantern") && name != "sea_lantern" || block.States.ContainsKey("dripstone_thickness"))
            return State("hanging") != 0 ? 1 : 0;
        // ponytail: a bell on a wall is not checked, its direction there is not known.
        if (name is "bell" or "grindstone")
            return block.States["attachment"] switch
            {
                "standing" => 0, "hanging" => 1,
                "side" when name == "grindstone" => VanillaPlacement.Face(State("direction")) ^ 1,
                _ => -1,
            };
        if (name == "cocoa")
            return VanillaPlacement.Face(State("direction"));
        if (name == "shelf_mushroom")
            return block.States["minecraft:cardinal_direction"] switch { "north" => 3, "south" => 2, "west" => 5, _ => 4 };
        if (name is "spore_blossom" or "hanging_roots" or "pale_hanging_moss" or "weeping_vines" || name.StartsWith("cave_vines")
            || name == "mangrove_propagule" && State("hanging") != 0)
            return 1;
        if (name.EndsWith("candle") || name.EndsWith("_coral") || name.EndsWith("_coral_fan"))
            return 0;
        return -1;
    }

    /// <summary>True when <paramref name="holder"/>, on the side of <see cref="HeldFrom"/>, holds <paramref name="block"/>.</summary>
    public static bool Holds(BlockType block, BlockType? holder)
    {
        if (holder is null || Entities.BlockPhysics.IsSolid(holder))
            return true; // unloaded chunk: leave it
        var name = Short(block);
        if (name is "wall_banner" or "frame" or "glow_frame" or "grindstone" || name.EndsWith("wall_sign") || name.EndsWith("hanging_sign"))
            return !holder.IsAir && !Fluids.IsLiquid(holder);
        return name.StartsWith("cave_vines") ? Short(holder).StartsWith("cave_vines")
            : name is "weeping_vines" or "pale_hanging_moss" && holder.Name == block.Name;
    }

    /// <summary>True when <paramref name="block"/> cannot stand at (x, y, z): nothing holds it there.</summary>
    public static bool Unsupported(Func<int, int, int, BlockType?> get, int x, int y, int z, BlockType block)
    {
        if (HeldFrom(block) is >= 0 and var side)
        {
            var (dx, dy, dz) = Network.BedrockConnection.FaceOffset(side);
            return !Holds(block, get(x + dx, y + dy, z + dz));
        }
        if (block.Name is "minecraft:chorus_plant" or "minecraft:chorus_flower")
            return !ChorusHeld(get, x, y, z);
        return Unsupported(block, get(x, y - 1, z)) || block.Name == "minecraft:cactus" && CactusTouched(get, x, y, z);
    }

    private static readonly (int X, int Z, int Bit)[] Around = [(0, 1, 1), (-1, 0, 2), (0, -1, 4), (1, 0, 8)]; // vine bits: south, west, north, east

    /// <summary>A solid block or lava beside a cactus breaks it.</summary>
    public static bool CactusTouched(Func<int, int, int, BlockType?> get, int x, int y, int z) =>
        Around.Any(a => get(x + a.X, y, z + a.Z) is { } side && (Entities.BlockPhysics.IsSolid(side) || side.Name is "minecraft:lava" or "minecraft:flowing_lava"));

    /// <summary>Chorus stands on end stone or chorus, or grows from the side of a stem that does.</summary>
    public static bool ChorusHeld(Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        static bool Stands(BlockType? below) => below is null || below.Name is "minecraft:chorus_plant" or "minecraft:end_stone";
        return Stands(get(x, y - 1, z)) || Around.Any(a => get(x + a.X, y, z + a.Z) is { } side
            && side.Name == "minecraft:chorus_plant" && (get(x, y, z)?.Name == "minecraft:chorus_flower" || Stands(get(x + a.X, y - 1, z + a.Z))));
    }

    /// <summary>The sides of a vine that still hold: a solid block there, or the same side of the vine above.</summary>
    public static int VineSides(Func<int, int, int, BlockType?> get, int x, int y, int z, int bits)
    {
        var above = get(x, y + 1, z) is { Name: "minecraft:vine" } vine ? Convert.ToInt32(vine.States["vine_direction_bits"]) : 0;
        foreach (var (dx, dz, bit) in Around)
            if ((bits & bit) != 0 && (above & bit) == 0 && get(x + dx, y, z + dz) is { } wall && !Entities.BlockPhysics.IsSolid(wall))
                bits &= ~bit;
        return bits;
    }

    /// <summary>True when <paramref name="block"/> (at the position above <paramref name="below"/>) has lost what holds it.</summary>
    public static bool Unsupported(BlockType block, BlockType? below)
    {
        if (block.IsAir || below is null)
            return false; // unloaded chunk under it: leave it
        var name = Short(block);
        var under = Short(below);
        if (HeldFrom(block) > 0)
            return false; // on a wall or a ceiling
        // The top half of a door or a tall plant goes with its lower half.
        if (block.States.GetValueOrDefault("upper_block_bit") is byte and not 0)
            return below.Name != block.Name;
        if (Columns.TryGetValue(name, out var holders))
            return !holders.Contains(under) && (name is "reeds" or "cactus" || !Entities.BlockPhysics.IsSolid(below));
        // A torch on a wall, a hanging lantern... only the ones standing on the ground are checked.
        if (block.States.GetValueOrDefault("torch_facing_direction") is string facing && facing is not ("top" or "unknown"))
            return false;
        if (block.States.GetValueOrDefault("lever_direction") is string lever && !lever.StartsWith("up_"))
            return false; // on a wall or a ceiling
        if (block.Name.EndsWith("_carpet") || name == "standing_banner" || name.EndsWith("standing_sign"))
            return below.IsAir;
        if (!OnGround.Contains(name) && !block.Name.EndsWith("_sapling") && !block.Name.EndsWith("_door") && !block.Name.EndsWith("_pressure_plate"))
            return false;
        if (name == "waterlily")
            return below.Name is not ("minecraft:water" or "minecraft:flowing_water" or "minecraft:ice");
        return !Entities.BlockPhysics.IsSolid(below) && !(name is "snow_layer" && under is "ice" or "packed_ice");
    }
}
