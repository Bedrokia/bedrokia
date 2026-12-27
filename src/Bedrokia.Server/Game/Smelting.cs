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
using Bedrokia.Server.Game.Custom.Items;

namespace Bedrokia.Server.Game;

/// <summary>
/// Furnace, blast furnace and smoker rules: what smelts into what, fuel burn times and cook times
/// (vanilla values; Dragonfly, MIT, keeps them per item in item/*.go SmeltInfo and FuelInfo).
/// </summary>
public static class Smelting
{
    public const int FurnaceCookTicks = 200, FastCookTicks = 100;

    // The furnace recipes of the game's own data (crafting_data.nbt): furnace kind and input item -> output, and the input's data value.
    private static readonly FrozenDictionary<(string Furnace, string Input), (string Output, Recipe Recipe)> Results = LoadResults();

    private static FrozenDictionary<(string, string), (string, Recipe)> LoadResults()
    {
        var results = new Dictionary<(string, string), (string, Recipe)>();
        foreach (var recipe in Recipes.All)
        {
            if (recipe.Block is not ("furnace" or "blast_furnace" or "smoker") || recipe.Inputs is not [var input] || recipe.Outputs is not [var output])
                continue;
            var kind = recipe.Block switch { "furnace" => "Furnace", "blast_furnace" => "BlastFurnace", _ => "Smoker" };
            foreach (var name in input.Tag.Length > 0 ? Recipes.TagItems(input.Tag) : [input.Name])
                results.TryAdd((kind, name), (output.Type.Name["minecraft:".Length..], recipe));
        }
        return results.ToFrozenDictionary();
    }

    /// <summary>What <paramref name="item"/> becomes in this kind of furnace (Furnace, BlastFurnace, Smoker), or null.</summary>
    public static string? Result(string furnace, ItemStack item) =>
        Results.TryGetValue((furnace, item.Type.Name), out var known) && !Recipes.IsRemoved(known.Recipe) && known.Recipe.Inputs[0].Matches(item) ? known.Output : null;

    /// <summary>
    /// Experience for smelting one <paramref name="result"/>: a whole part, and a chance of one more point (Dragonfly, MIT,
    /// item/*.go SmeltInfo; it has none for leaf litter, resin, chorus fruit, basalt and cactus: vanilla's).
    /// </summary>
    public static double Experience(string result) => result switch
    {
        "netherite_scrap" => 2,
        "gold_ingot" or "diamond" or "emerald" => 1,
        "iron_ingot" or "copper_ingot" or "redstone" => 0.7,
        "hardened_clay" or "baked_potato" => 0.35,
        _ when result.StartsWith("cooked_") => 0.35,
        "brick" => 0.3,
        "lapis_lazuli" or "quartz" or "green_dye" => 0.2,
        "charcoal" or "sponge" => 0.15,
        _ => 0.1,
    };

    // Crimson and warped wood does not burn.
    private static readonly string[] Woods = ["oak_", "spruce_", "birch_", "jungle_", "acacia_", "dark_oak_", "mangrove_", "cherry_", "pale_oak_", "poplar_", "bamboo_"];

    /// <summary>Burn time of a fuel in ticks, 0 if it does not burn (Dragonfly FuelInfo; vanilla values for what it lacks).</summary>
    public static int BurnTicks(ItemStack item)
    {
        if (CustomItemRegistry.Get(item.Type.Name)?.GetComponent<FuelItemComponent>() is { } fuel)
            return (int)(fuel.DurationSeconds * 20);
        if (!item.Type.Name.StartsWith("minecraft:"))
            return 0;
        var name = item.Type.Name["minecraft:".Length..];
        return name switch
        {
            "coal" or "charcoal" => 1600,
            "coal_block" => 16000,
            "lava_bucket" => 20000,
            "blaze_rod" => 2400,
            "dried_kelp_block" => 4000,
            "boat" or "chest_boat" => 1200,
            "stick" or "azalea" or "flowering_azalea" or "mangrove_propagule" or "deadbush" or "leaf_litter" or "short_dry_grass" or "tall_dry_grass"
                or "wool" or "sapling" => 100,
            "bamboo" or "scaffolding" => 50,
            "bowl" or "bow" => 200,
            "crafting_table" or "cartography_table" or "fletching_table" or "smithing_table" or "loom" or "lectern" or "composter" or "barrel"
                or "chest" or "trapped_chest" or "bookshelf" or "chiseled_bookshelf" or "jukebox" or "noteblock" or "daylight_detector"
                or "bee_nest" or "beehive" or "ladder" or "banner" or "crossbow" or "fishing_rod" or "mangrove_roots"
                or "fence_gate" or "trapdoor" or "wooden_pressure_plate" => 300,
            "wooden_button" => 100,
            "wooden_slab" => 150,
            _ when name.StartsWith("wooden_") => 200, // tools and the oak door
            _ when name.EndsWith("_wool") => 100,
            _ when name.EndsWith("_carpet") && !name.EndsWith("moss_carpet") => 67,
            _ => WoodBurnTicks(name.StartsWith("stripped_") ? name["stripped_".Length..] : name),
        };
    }

    private static int WoodBurnTicks(string name)
    {
        if (Woods.FirstOrDefault(w => name.StartsWith(w)) is not { } wood)
            return 0;
        return name[wood.Length..] switch
        {
            "log" or "wood" or "planks" or "fence" or "fence_gate" or "stairs" or "trapdoor" or "pressure_plate" or "shelf" or "block"
                or "mosaic" or "mosaic_stairs" => 300,
            "slab" or "mosaic_slab" => 150,
            "door" or "sign" or "hanging_sign" => 200,
            "button" or "sapling" => 100,
            "boat" or "chest_boat" or "raft" or "chest_raft" => 1200,
            _ => 0,
        };
    }
}
