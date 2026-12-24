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
/// What a block drops when broken in survival, following vanilla rules: by default the item of the same name;
/// the exceptions below cover the common blocks (ores, stone, plants...). Fortune and Silk Touch are not handled.
/// </summary>
/// <remarks>ponytail: curated subset of vanilla loot tables; extend the tables when a block drops the wrong thing.</remarks>
public static class DropRules
{
    /// <summary>
    /// Block name → the tools that mine it faster, and the lowest tier that harvests it (0 wood and gold, 1 stone and
    /// copper, 2 iron, 3 diamond, -1: it drops whatever breaks it).
    /// </summary>
    private static readonly FrozenDictionary<string, (string[] Kinds, int Tier)> Tools = LoadTools().ToFrozenDictionary();

    /// <summary>Block name → (item, min count, max count); an empty item means "drops nothing".</summary>
    private static readonly FrozenDictionary<string, (string Item, int Min, int Max)> Special = new Dictionary<string, (string Item, int Min, int Max)>
    {
        ["stone"] = ("cobblestone", 1, 1), ["deepslate"] = ("cobbled_deepslate", 1, 1),
        ["grass_block"] = ("dirt", 1, 1), ["mycelium"] = ("dirt", 1, 1), ["podzol"] = ("dirt", 1, 1),
        ["farmland"] = ("dirt", 1, 1),
        ["coal_ore"] = ("coal", 1, 1), ["deepslate_coal_ore"] = ("coal", 1, 1),
        ["iron_ore"] = ("raw_iron", 1, 1), ["deepslate_iron_ore"] = ("raw_iron", 1, 1),
        ["copper_ore"] = ("raw_copper", 2, 5), ["deepslate_copper_ore"] = ("raw_copper", 2, 5),
        ["gold_ore"] = ("raw_gold", 1, 1), ["deepslate_gold_ore"] = ("raw_gold", 1, 1),
        ["diamond_ore"] = ("diamond", 1, 1), ["deepslate_diamond_ore"] = ("diamond", 1, 1),
        ["emerald_ore"] = ("emerald", 1, 1), ["deepslate_emerald_ore"] = ("emerald", 1, 1),
        ["lapis_ore"] = ("lapis_lazuli", 4, 9), ["deepslate_lapis_ore"] = ("lapis_lazuli", 4, 9),
        ["redstone_ore"] = ("redstone", 4, 5), ["deepslate_redstone_ore"] = ("redstone", 4, 5),
        ["lit_redstone_ore"] = ("redstone", 4, 5), ["lit_deepslate_redstone_ore"] = ("redstone", 4, 5),
        ["quartz_ore"] = ("quartz", 1, 1), ["nether_gold_ore"] = ("gold_nugget", 2, 6),
        ["clay"] = ("clay_ball", 4, 4), ["glowstone"] = ("glowstone_dust", 2, 4), ["snow_layer"] = ("snowball", 1, 1),
        ["snow"] = ("snowball", 4, 4), ["bookshelf"] = ("book", 3, 3), ["melon_block"] = ("melon_slice", 3, 7),
        ["lit_furnace"] = ("furnace", 1, 1), ["redstone_wire"] = ("redstone", 1, 1), ["sea_lantern"] = ("prismarine_crystals", 2, 3),
        ["glass"] = ("", 0, 0), ["glass_pane"] = ("", 0, 0), ["ice"] = ("", 0, 0), ["packed_ice"] = ("", 0, 0),
        ["blue_ice"] = ("", 0, 0), ["short_grass"] = ("", 0, 0), ["tall_grass"] = ("", 0, 0), ["fern"] = ("", 0, 0),
        ["large_fern"] = ("", 0, 0), ["deadbush"] = ("stick", 0, 2), ["vine"] = ("", 0, 0), ["fire"] = ("", 0, 0),
        ["water"] = ("", 0, 0), ["lava"] = ("", 0, 0), ["flowing_water"] = ("", 0, 0), ["flowing_lava"] = ("", 0, 0),
        ["budding_amethyst"] = ("", 0, 0), ["mob_spawner"] = ("", 0, 0), ["brittle_ice"] = ("", 0, 0), ["grass_path"] = ("dirt", 1, 1),
        ["ender_chest"] = ("obsidian", 8, 8), ["campfire"] = ("charcoal", 2, 2), ["soul_campfire"] = ("soul_soil", 1, 1),
        ["crimson_nylium"] = ("netherrack", 1, 1), ["warped_nylium"] = ("netherrack", 1, 1), ["creaking_heart"] = ("resin_clump", 1, 3),
        ["chorus_plant"] = ("chorus_fruit", 0, 1), ["amethyst_cluster"] = ("amethyst_shard", 4, 4),
        // Huge mushrooms: two breaks in nine give one mushroom or two.
        ["brown_mushroom_block"] = ("brown_mushroom", -6, 2), ["red_mushroom_block"] = ("red_mushroom", -6, 2),
        // Silk Touch (or shears for the plants) or nothing.
        ["small_amethyst_bud"] = ("", 0, 0), ["medium_amethyst_bud"] = ("", 0, 0), ["large_amethyst_bud"] = ("", 0, 0), ["mushroom_stem"] = ("", 0, 0),
        ["sculk"] = ("", 0, 0), ["sculk_vein"] = ("", 0, 0), ["sculk_catalyst"] = ("", 0, 0), ["sculk_sensor"] = ("", 0, 0),
        ["calibrated_sculk_sensor"] = ("", 0, 0), ["sculk_shrieker"] = ("", 0, 0), ["turtle_egg"] = ("", 0, 0), ["bee_nest"] = ("", 0, 0),
        ["chiseled_bookshelf"] = ("", 0, 0), ["glow_lichen"] = ("", 0, 0), ["seagrass"] = ("", 0, 0), ["hanging_roots"] = ("", 0, 0),
        ["nether_sprouts"] = ("", 0, 0), ["small_dripleaf_block"] = ("", 0, 0), ["pale_hanging_moss"] = ("", 0, 0), ["bush"] = ("", 0, 0),
        ["short_dry_grass"] = ("", 0, 0), ["tall_dry_grass"] = ("", 0, 0),
        // Never, whatever the tool.
        ["suspicious_sand"] = ("", 0, 0), ["suspicious_gravel"] = ("", 0, 0), ["trial_spawner"] = ("", 0, 0), ["vault"] = ("", 0, 0),
        ["reinforced_deepslate"] = ("", 0, 0), ["frog_spawn"] = ("", 0, 0), ["soul_fire"] = ("", 0, 0), ["bubble_column"] = ("", 0, 0),
    }.ToFrozenDictionary();

    // Without Silk Touch corals drop nothing, but their dead blocks.
    private static bool IsCoral(string name) => name.EndsWith("_coral") || name.EndsWith("_coral_fan") || name.EndsWith("_coral_wall_fan");
    private static bool IsLiveCoralBlock(string name) => name.EndsWith("_coral_block") && !name.StartsWith("dead_");

    /// <summary>Leaves: sapling (5 %) and, for oak and dark oak, apple (0.5 %).</summary>
    private static readonly FrozenDictionary<string, string> LeafSaplings = new Dictionary<string, string>
    {
        ["oak_leaves"] = "oak_sapling", ["birch_leaves"] = "birch_sapling", ["spruce_leaves"] = "spruce_sapling",
        ["jungle_leaves"] = "jungle_sapling", ["acacia_leaves"] = "acacia_sapling", ["dark_oak_leaves"] = "dark_oak_sapling",
        ["cherry_leaves"] = "cherry_sapling", ["mangrove_leaves"] = "", ["azalea_leaves"] = "azalea",
        ["azalea_leaves_flowered"] = "flowering_azalea", ["pale_oak_leaves"] = "pale_oak_sapling",
        ["red_poplar_leaves"] = "poplar_sapling", ["orange_poplar_leaves"] = "poplar_sapling", ["yellow_poplar_leaves"] = "poplar_sapling",
    }.ToFrozenDictionary();

    /// <summary>Items dropped when <paramref name="block"/> is broken in survival with <paramref name="tool"/> held.</summary>
    public static List<ItemStack> Drops(BlockType block, ItemStack? tool, Random random)
    {
        var drops = new List<ItemStack>();
        if (!block.Name.StartsWith("minecraft:"))
        {
            if (ItemStack.Of(block.Name, 1) is { } customDrop)
                drops.Add(customDrop);
            return drops;
        }
        var name = block.Name["minecraft:".Length..];

        // Shears collect leaves and plants themselves.
        if (IsTool(tool?.Type.Name, "shears") && (name.EndsWith("_leaves") || ShearedPlants.Contains(name)))
        {
            Add(drops, name is "tall_grass" ? "short_grass" : name is "large_fern" ? "fern" : name, name is "tall_grass" or "large_fern" ? 2 : 1);
            return drops;
        }

        if (name == "web" && IsTool(tool?.Type.Name, "sword"))
        {
            Add(drops, "string", 1);
            return drops;
        }
        if (!CanHarvest(name, tool))
            return drops; // wrong or no tool: vanilla drops nothing

        var silkTouch = Enchanting.Level(tool, "silk_touch");
        var fortune = Enchanting.Level(tool, "fortune");

        // Silk Touch takes precedence over Fortune and normal drops, for the blocks that do not drop themselves.
        if (silkTouch > 0 && SilkTouchable(name))
        {
            Add(drops, name.StartsWith("lit_") ? name[4..] : name.StartsWith("infested_") ? name["infested_".Length..] : name.Replace("_wall_fan", "_fan"),
                name == "turtle_egg" ? VanillaPlacement.Pieces(block) : 1);
            return drops;
        }
        if (name.StartsWith("infested_") || IsCoral(name))
            return drops;
        if (IsLiveCoralBlock(name))
        {
            Add(drops, "dead_" + name, 1);
            return drops;
        }
        if (name is "weeping_vines" or "twisting_vines" && random.NextDouble() >= fortune switch { 0 => 0.33, 1 => 0.55, 2 => 0.77, _ => 1.0 })
            return drops;
        if (name == "gilded_blackstone" && random.NextDouble() < fortune switch { 0 => 0.1, 1 => 1 / 7d, 2 => 0.25, _ => 1.0 })
        {
            Add(drops, "gold_nugget", random.Next(2, 6));
            return drops;
        }

        if (LeafSaplings.TryGetValue(name, out var sapling))
        {
            var level = Math.Min(fortune, 3);
            var saplingChance = (name == "jungle_leaves" ? new[] { 0.025, 0.0278, 0.03125, 0.0417 } : [0.05, 0.0625, 0.0833, 0.10])[level];
            if (random.NextDouble() < new[] { 0.02, 0.0222, 0.025, 0.0333 }[level])
                Add(drops, "stick", random.Next(1, 3));
            if (sapling.Length > 0 && random.NextDouble() < saplingChance)
                Add(drops, sapling, 1);
            if (name is "oak_leaves" or "dark_oak_leaves" && random.NextDouble() < new[] { 0.005, 0.00556, 0.00625, 0.00833 }[level])
                Add(drops, "apple", 1);
            return drops;
        }
        if (name is "short_grass" or "tall_grass" or "fern" or "large_fern" && random.NextDouble() < 0.125)
        {
            Add(drops, "wheat_seeds", 1);
            return drops;
        }
        if (name == "gravel")
        {
            var flintChance = fortune switch { 0 => 0.10, 1 => 0.14, 2 => 0.25, _ => 1.0 };
            if (random.NextDouble() < flintChance)
            {
                Add(drops, "flint", 1);
                return drops;
            }
        }

        if (Crop(block, name, random) is { } harvest)
        {
            foreach (var (item, count) in harvest)
                if (count > 0)
                    Add(drops, item, count);
            return drops;
        }
        if (Alias(name) is { } alias)
        {
            if (alias.Length > 0)
                Add(drops, alias, 1);
            return drops;
        }
        if (Special.TryGetValue(name, out var rule))
        {
            if (rule.Item.Length > 0)
            {
                var count = random.Next(rule.Min, rule.Max + 1);
                if (name == "amethyst_cluster" && !IsTool(tool?.Type.Name, "pickaxe"))
                    count = 2;
                // Fortune adds up to one a level, or multiplies.
                if (fortune > 0 && name is "redstone_ore" or "deepslate_redstone_ore" or "lit_redstone_ore" or "lit_deepslate_redstone_ore")
                    count += random.Next(fortune + 1);
                else if (fortune > 0 && name is "glowstone" or "melon_block" or "sea_lantern")
                    count = Math.Min(count + random.Next(fortune + 1), name switch { "glowstone" => 4, "melon_block" => 9, _ => 5 });
                else if (fortune > 0 && (name.EndsWith("_ore") || name == "amethyst_cluster"))
                {
                    var k = random.Next(fortune + 2);
                    var multiplier = k <= 1 ? 1 : k;
                    if (multiplier > 1)
                        count = rule.Min == 1 && rule.Max == 1 ? multiplier : count * multiplier;
                }
                Add(drops, rule.Item, count);
            }
            return drops;
        }
        if (name.EndsWith("_door") || name.EndsWith("_bed") || name.Contains("double_slab") || name.Contains("double_cut_copper"))
        {
            // ponytail: two-block and double blocks drop their base item once.
            Add(drops, name.Replace("double_slab", "slab").Replace("double_cut", "cut"), name.Contains("double_") ? 2 : 1);
            return drops;
        }
        var pieces = name == "shelf_mushroom" ? State(block, "growth") + 1
            : name == "resin_clump" ? Math.Max(1, System.Numerics.BitOperations.PopCount((uint)State(block, "multi_face_direction_bits")))
            : VanillaPlacement.Pieces(block);
        Add(drops, name, pieces);
        return drops;
    }

    private static void Add(List<ItemStack> drops, string item, int count)
    {
        if (count > 0 && ItemStack.Of(item, count) is { } stack)
            drops.Add(stack);
    }

    private static readonly FrozenDictionary<string, float> Hardness = LoadHardness().ToFrozenDictionary();

    private static readonly FrozenSet<string> ShearedPlants = new[]
    {
        "short_grass", "tall_grass", "fern", "large_fern", "deadbush", "vine", "seagrass", "glow_lichen", "web",
        "hanging_roots", "nether_sprouts", "twisting_vines", "weeping_vines", "cave_vines",
        "short_dry_grass", "tall_dry_grass", "bush", "small_dripleaf_block", "pale_hanging_moss",
    }.ToFrozenSet();

    // What Silk Touch changes: the blocks that drop something else, or nothing. The others already drop themselves.
    private static readonly FrozenSet<string> NoSilkTouch = new[]
    {
        "farmland", "grass_path", "infested_stone", "lit_furnace", "redstone_wire", "fire", "soul_fire", "water", "lava", "flowing_water", "flowing_lava",
        "budding_amethyst", "mob_spawner", "trial_spawner", "vault", "snow_layer",
        "suspicious_sand", "suspicious_gravel", "reinforced_deepslate", "frog_spawn", "bubble_column",
    }.ToFrozenSet();

    private static bool SilkTouchable(string name) => Special.ContainsKey(name) && !NoSilkTouch.Contains(name)
        || LeafSaplings.ContainsKey(name) || name is "gravel" or "gilded_blackstone" || name.StartsWith("infested_") || IsCoral(name) || IsLiveCoralBlock(name) || name.EndsWith("_stained_glass") || name.EndsWith("_stained_glass_pane");

    private static int State(BlockType block, string key) => block.States.TryGetValue(key, out var v) ? Convert.ToInt32(v) : 0;

    // Crops give their harvest when grown, their seed (or one crop) before.
    private static (string Item, int Count)[]? Crop(BlockType block, string name, Random random) => name switch
    {
        "wheat" => State(block, "growth") >= 7 ? [("wheat", 1), ("wheat_seeds", random.Next(0, 4))] : [("wheat_seeds", 1)],
        "carrots" => [("carrot", State(block, "growth") >= 7 ? random.Next(1, 5) : 1)],
        "potatoes" => State(block, "growth") >= 7
            ? [("potato", random.Next(1, 5)), ("poisonous_potato", random.NextDouble() < 0.02 ? 1 : 0)]
            : [("potato", 1)],
        "beetroot" => State(block, "growth") >= 7 ? [("beetroot", 1), ("beetroot_seeds", random.Next(1, 4))] : [("beetroot_seeds", 1)],
        "nether_wart" => [("nether_wart", State(block, "age") >= 3 ? random.Next(2, 5) : 1)],
        "cocoa" => [("cocoa_beans", State(block, "age") >= 2 ? random.Next(2, 4) : 1)],
        "pumpkin_stem" or "attached_pumpkin_stem" => [("pumpkin_seeds", random.Next(0, 2))],
        "melon_stem" or "attached_melon_stem" => [("melon_seeds", random.Next(0, 2))],
        "sweet_berry_bush" => [("sweet_berries", State(block, "growth") >= 2 ? random.Next(1, 4) : 0)],
        "torchflower_crop" => [("torchflower_seeds", 1)],
        "pitcher_crop" => [("pitcher_pod", 1)],
        "cave_vines_body_with_berries" or "cave_vines_head_with_berries" => [("glow_berries", 1)],
        _ => null,
    };

    // Blocks whose item has another name; "" drops nothing.
    private static string? Alias(string name) => name switch
    {
        "reeds" => "sugar_cane",
        "standing_sign" or "wall_sign" => "oak_sign",
        "darkoak_standing_sign" or "darkoak_wall_sign" => "dark_oak_sign",
        _ when name.EndsWith("candle_cake") => name[..^"_cake".Length],
        _ when name.EndsWith("_standing_sign") => name.Replace("_standing_sign", "_sign"),
        _ when name.EndsWith("_wall_sign") => name.Replace("_wall_sign", "_sign"),
        "standing_banner" or "wall_banner" => "banner",
        "unpowered_repeater" or "powered_repeater" => "repeater",
        "unpowered_comparator" or "powered_comparator" => "comparator",
        "tripwire" or "trip_wire" => "string",
        "lit_redstone_lamp" => "redstone_lamp",
        "unlit_redstone_torch" => "redstone_torch",
        "daylight_detector_inverted" => "daylight_detector",
        "lit_blast_furnace" => "blast_furnace",
        "lit_smoker" => "smoker",
        "bamboo_sapling" => "bamboo",
        "cake" or "frosted_ice" or "powder_snow" or "piston_arm_collision" or "sticky_piston_arm_collision" or "moving_block"
            or "cave_vines" or "cave_vines_body_with_berries" or "cave_vines_head_with_berries" or "end_portal" or "portal" => "",
        _ when name.EndsWith("_stained_glass") || name.EndsWith("_stained_glass_pane") => "",
        _ => null,
    };

    /// <summary>How long a block takes to break (0: at once), Bedrock values.</summary>
    public static float HardnessOf(BlockType block) =>
        CustomBlocks.TryGetValue(block.Name, out var custom) ? custom.Hardness : Hardness.GetValueOrDefault(block.Name, 1.5f);

    // Custom blocks: hardness and the tools that mine them faster. Any tool or none harvests them, as for the client.
    private static readonly Dictionary<string, (float Hardness, string[] Kinds)> CustomBlocks = [];

    internal static void RegisterBlock(string name, float hardness, string[] kinds) => CustomBlocks[name] = (hardness, kinds);

    /// <summary>
    /// Ticks needed to break <paramref name="block"/> with <paramref name="tool"/> (0 = instant).
    /// Formula from Dragonfly (MIT) block/break_info.go: tool speed / hardness, / 30 if harvestable else / 100.
    /// </summary>
    public static int BreakTicks(BlockType block, ItemStack? tool)
    {
        var hardness = HardnessOf(block);
        if (hardness <= 0)
            return 0;
        var name = block.Name.StartsWith("minecraft:") ? block.Name["minecraft:".Length..] : block.Name;
        var kinds = ToolKinds(tool?.Type.Name);
        if (kinds.Contains("sword") && name is "bamboo" or "bamboo_sapling")
            return 0;
        var canHarvest = CanHarvest(name, tool);
        var faster = CustomBlocks.TryGetValue(name, out var custom) ? custom.Kinds : Tools.GetValueOrDefault(name).Kinds ?? [];
        var speed = canHarvest && kinds.FirstOrDefault(faster.Contains) is { } kind ? ToolSpeed(kind, tool, name) : 1.0;
        if (speed > 1 && Enchanting.Level(tool, "efficiency") is var efficiency and > 0)
            speed += efficiency * efficiency + 1;
        var damage = speed / hardness / (canHarvest ? 30.0 : 100.0);
        return damage >= 1 ? 0 : (int)Math.Ceiling(1 / damage);
    }

    /// <summary>The tool that mines a vanilla block fastest: pickaxe, axe, shovel, hoe, shears, sword, or "" for none.</summary>
    public static string EffectiveTool(BlockType block) =>
        block.Name.StartsWith("minecraft:") && Tools.TryGetValue(block.Name["minecraft:".Length..], out var tools) ? tools.Kinds[0] : "";

    internal static bool CanHarvest(string block, ItemStack? tool) =>
        !Tools.TryGetValue(block, out var needed) || needed.Tier < 0
        || ToolInfo(tool).Level >= needed.Tier && ToolKinds(tool?.Type.Name).Any(needed.Kinds.Contains);

    // Custom tools (plugins): kinds (pickaxe, axe, shovel, hoe, sword, shears), harvest level (0 wood .. 3 diamond, 4 netherite) and speed.
    private static readonly Dictionary<string, (string[] Kinds, int Level, double Speed)> CustomTools = [];

    /// <summary>Makes a custom item work like a vanilla tool: which blocks, which ores it can harvest, how fast.</summary>
    /// <param name="kind">One kind, or several separated by spaces: "pickaxe axe shovel".</param>
    public static void RegisterTool(string itemName, string kind, int level, double speed) => CustomTools[itemName] = (kind.Split(' '), level, speed);

    /// <summary>Whether an item ("diamond_axe" or "minecraft:diamond_axe", custom or not) works as that kind of tool.</summary>
    public static bool IsTool(string? itemName, string kind) => ToolKinds(itemName).Contains(kind);

    /// <summary>
    /// What a held item is as a tool: kind (pickaxe, axe, shovel, hoe, sword, shears, or "" for none) and harvest level
    /// (0 wood/gold, 1 stone, 2 iron, 3 diamond, 4 netherite, -1 for none). Custom tools from <see cref="RegisterTool"/>: their first kind.
    /// </summary>
    public static (string Kind, int Level) ToolInfo(ItemStack? tool)
    {
        if (tool is not null && CustomTools.TryGetValue(tool.Type.Name, out var custom))
            return (custom.Kinds[0], custom.Level);
        if (ToolKinds(tool?.Type.Name) is not [var kind, ..])
            return ("", -1);
        return (kind, tool!.Type.Name.Split(':')[1].Split('_')[0] switch
        {
            "wooden" or "golden" or "shears" => 0,
            "stone" or "copper" => 1,
            "iron" => 2,
            "diamond" => 3,
            "netherite" => 4,
            _ => -1,
        });
    }

    private static readonly string[][] VanillaKinds = [["pickaxe"], ["axe"], ["shovel"], ["hoe"], ["sword"], ["shears"]];

    private static string[] ToolKinds(string? name)
    {
        if (name is null)
            return [];
        if (!name.Contains(':'))
            name = "minecraft:" + name;
        if (CustomTools.TryGetValue(name, out var custom))
            return custom.Kinds;
        if (name == "minecraft:shears")
            return VanillaKinds[^1];
        foreach (var kinds in VanillaKinds)
            if (name.EndsWith("_" + kinds[0]))
                return kinds;
        return [];
    }

    private static double ToolSpeed(string kind, ItemStack? tool, string block) =>
        kind is "sword" or "shears" && (block == "web" || kind == "shears" && block.Contains("leaves")) ? 15
        : tool is not null && CustomTools.TryGetValue(tool.Type.Name, out var custom) ? custom.Speed
        : kind is "sword" or "shears" ? kind == "shears" && block.Contains("wool") ? 5 : 1.5
        : tool?.Type.Name.Split(':')[1].Split('_')[0] switch
    {
        "wooden" => 2,
        "stone" => 4,
        "copper" => 5,
        "iron" => 6,
        "diamond" => 8,
        "netherite" => 9,
        "golden" => 12,
        _ => 1,
    };

    private static Dictionary<string, (string[], int)> LoadTools()
    {
        using var stream = typeof(DropRules).Assembly.GetManifestResourceStream("block_tools.tsv")
                           ?? throw new InvalidOperationException("block_tools.tsv resource is missing.");
        using var reader = new StreamReader(stream);
        var tools = new Dictionary<string, (string[], int)>();
        while (reader.ReadLine() is { } line)
            if (line.Split('\t') is [var name, var kinds, var tier] && name.StartsWith("minecraft:"))
                tools[name["minecraft:".Length..]] = (kinds.Split(' '), tier.Length == 0 ? -1 : int.Parse(tier));
        return tools;
    }

    private static Dictionary<string, float> LoadHardness()
    {
        using var stream = typeof(DropRules).Assembly.GetManifestResourceStream("block_hardness.tsv")
                           ?? throw new InvalidOperationException("block_hardness.tsv resource is missing.");
        using var reader = new StreamReader(stream);
        var values = new Dictionary<string, float>();
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('\t');
            if (parts.Length == 2 && float.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var value))
                values[parts[0]] = value;
        }
        return values;
    }
}
