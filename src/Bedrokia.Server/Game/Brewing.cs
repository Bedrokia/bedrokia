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
using Bedrokia.Protocol;

namespace Bedrokia.Server.Game;

/// <summary>Brewing recipes from Dragonfly's (MIT) potion_data.nbt.</summary>
public static class Brewing
{
    public const int BrewTicks = 400, BrewsPerPowder = 20;

    // (bottle, its potion, ingredient) → the bottle it becomes; meta -1: any potion (gunpowder, dragon's breath).
    private static readonly FrozenDictionary<(string, int, string), (string Name, int Meta)> Results;
    private static readonly FrozenSet<string> Ingredients;

    static Brewing()
    {
        var results = new Dictionary<(string, int, string), (string, int)>();
        var root = Nbt.ReadAll(Data(), network: true)[0];
        foreach (OrderedDictionary<string, object> entry in ((NbtList)root["potions"]).Values)
        {
            var (input, reagent, output) = (Item(entry, "input"), Item(entry, "reagent"), Item(entry, "output"));
            results[(input.Name, input.Meta, reagent.Name)] = output;
        }
        foreach (OrderedDictionary<string, object> entry in ((NbtList)root["container_changes"]).Values)
            results[((string)entry["input"], -1, Item(entry, "reagent").Name)] = ((string)entry["output"], -1);
        Results = results.ToFrozenDictionary();
        Ingredients = results.Keys.Select(k => k.Item3).ToFrozenSet();
    }

    // Read here, not through Recipes: its static constructor needs this class (two threads could wait for each other).
    private static byte[] Data()
    {
        using var stream = typeof(Brewing).Assembly.GetManifestResourceStream("potion_data.nbt")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static (string Name, int Meta) Item(OrderedDictionary<string, object> entry, string key)
    {
        var item = (OrderedDictionary<string, object>)entry[key];
        return ((string)item["name"], item.TryGetValue("meta", out var meta) ? Convert.ToInt32(meta) : 0);
    }

    public static bool IsIngredient(ItemStack item) => Ingredients.Contains(item.Type.Name);

    public static bool IsBottle(ItemStack item) => item.Type.Name is "minecraft:potion" or "minecraft:splash_potion" or "minecraft:lingering_potion" or "minecraft:glass_bottle";

    /// <summary>What <paramref name="bottle"/> becomes with <paramref name="ingredient"/>, or null.</summary>
    public static ItemStack? Result(ItemStack? bottle, ItemStack? ingredient)
    {
        if (bottle is null || ingredient is null)
            return null;
        if (!Results.TryGetValue((bottle.Type.Name, bottle.Meta, ingredient.Type.Name), out var output)
            && !Results.TryGetValue((bottle.Type.Name, -1, ingredient.Type.Name), out output))
            return null;
        return Items.ByName(output.Name) is { } type ? new ItemStack(type, 1, output.Meta < 0 ? bottle.Meta : (short)output.Meta) : null;
    }

    /// <summary>The potion and potion container lists of the CraftingData packet.</summary>
    internal static byte[] RecipeLists()
    {
        static int Id(string name) => Items.ByName(name)!.RuntimeId;
        var known = Results.Where(r => Items.ByName(r.Key.Item1) is not null && Items.ByName(r.Key.Item3) is not null && Items.ByName(r.Value.Name) is not null)
            // Always in the same order (that of a hash table changes at each start): the proxy compares the lists of two servers.
            .OrderBy(r => $"{r.Key.Item1} {r.Key.Item2} {r.Key.Item3}", StringComparer.Ordinal).ToList();
        var potions = known.Where(r => r.Key.Item2 >= 0).ToList();
        var containers = known.Where(r => r.Key.Item2 < 0).ToList();
        var w = new BedrockWriter().VarUInt32((uint)potions.Count);
        foreach (var ((input, meta, reagent), output) in potions)
            w.VarInt32(Id(input)).VarInt32(meta).VarInt32(Id(reagent)).VarInt32(0).VarInt32(Id(output.Name)).VarInt32(output.Meta);
        w.VarUInt32((uint)containers.Count);
        foreach (var ((input, _, reagent), output) in containers)
            w.VarInt32(Id(input)).VarInt32(Id(reagent)).VarInt32(Id(output.Name));
        return w.ToArray();
    }
}
