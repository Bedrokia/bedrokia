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
using System.Text.Json;
using Bedrokia.Protocol;

namespace Bedrokia.Server.Game;

/// <summary>One recipe input: an item (meta 32767 = any variant), an item tag, or nothing (empty grid cell).</summary>
public sealed record Ingredient(string Name, int Meta, string Tag, int Count)
{
    public const int AnyMeta = short.MaxValue;

    // The data marks the holes of shaped recipes as "minecraft:air" x0: they must go out as empty descriptors,
    // otherwise the client never matches recipes with holes (armour, buckets, bowls...).
    public bool Empty => Tag.Length == 0 && (Name.Length == 0 || Name == "minecraft:air" || Count == 0);

    public bool Matches(ItemStack stack) => Tag.Length > 0
        ? Recipes.TagContains(Tag, stack.Type.Name)
        : stack.Type.Name == Name && (Meta == AnyMeta || stack.Meta == Meta);
}

/// <summary>A crafting recipe; <see cref="Block"/> is where it is crafted ("crafting_table", "furnace"...).</summary>
public sealed record Recipe(uint NetworkId, IReadOnlyList<Ingredient> Inputs, IReadOnlyList<ItemStack> Outputs, string Block)
{
    /// <summary>Columns of a shaped recipe (its inputs are row by row), 0 for a shapeless one.</summary>
    public int Width { get; init; }
}

/// <summary>
/// Vanilla recipes from Dragonfly's (MIT) crafting_data.nbt and item_tags.json, and the CraftingData packet
/// (gophertunnel packet/crafting_data.go, protocol 2193). Recipes using unknown items are skipped, like Dragonfly.
/// </summary>
public static class Recipes
{
    public const uint CraftingDataId = 52;

    private static readonly FrozenDictionary<uint, Recipe> ById;
    private static readonly FrozenDictionary<string, Recipe[]> ByResultItem;
    internal static readonly FrozenDictionary<string, FrozenSet<string>> Tags = LoadTags();

    static Recipes()
    {
        var byIdTemp = new Dictionary<uint, Recipe>();
        var byResultTemp = new Dictionary<string, List<Recipe>>();
        var root = Nbt.ReadAll(Resource("crafting_data.nbt"), network: true)[0];
        var multi = new BedrockWriter();
        uint multiCount = 0, next = 1;
        var multiIds = new HashSet<uint>();

        void IndexRecipe(Recipe r)
        {
            byIdTemp[r.NetworkId] = r;
            foreach (var outStack in r.Outputs)
            {
                if (!byResultTemp.TryGetValue(outStack.Type.Name, out var list))
                    byResultTemp[outStack.Type.Name] = list = [];
                list.Add(r);
            }
        }

        foreach (OrderedDictionary<string, object> entry in List(root, "shaped"))
        {
            if (Parse(entry, next) is not { } recipe)
                continue;
            recipe = recipe with { Width = Int(entry, "width") };
            IndexRecipe(recipe);
            var shaped = new BedrockWriter().String(RecipeId(next)).VarInt32(Int(entry, "width")).VarInt32(Int(entry, "height"));
            WriteRecipeBody(shaped, recipe, Int(entry, "priority"), shapedSymmetry: true);
            Shaped.Add((next++, shaped.ToArray()));
        }
        foreach (var (key, list) in new[] { ("shapeless", Shapeless), ("shulker_box", ShulkerBoxes) })
        foreach (OrderedDictionary<string, object> entry in List(root, key))
        {
            if (Parse(entry, next) is not { } recipe)
                continue;
            IndexRecipe(recipe);
            var writer = new BedrockWriter().String(RecipeId(next));
            WriteRecipeBody(writer, recipe, Int(entry, "priority"), shapedSymmetry: false);
            list.Add((next++, writer.ToArray()));
        }
        foreach (var id in List(root, "multi"))
        {
            if (id is not string text || !Guid.TryParse(text, out var uuid))
                continue;
            multiIds.Add(next);
            multi.Uuid(uuid).VarUInt32(next++);
            multiCount++;
        }
        MultiIds = multiIds.ToFrozenSet();

        ByResultItem = byResultTemp.ToFrozenDictionary(k => k.Key, k => k.Value.ToArray());

        Multi = new BedrockWriter().VarUInt32(multiCount).Bytes(multi.ToArray()).ToArray();
        // Smithing: the data lists base, addition, template; the packet wants template, base, addition.
        var smithing = Nbt.ReadAll(Resource("smithing_data.nbt"), network: true)[0];
        foreach (var (kind, list) in new[] { ("transform", Transforms), ("trim", Trims) })
        {
            foreach (OrderedDictionary<string, object> entry in List(smithing, kind))
            {
                if (Parse(entry, next, needsOutput: kind == "transform") is not { Inputs.Count: 3 } recipe)
                    continue;
                byIdTemp[recipe.NetworkId] = recipe;
                next++;
                var writer = new BedrockWriter().String(RecipeId(recipe.NetworkId));
                WriteDescriptor(writer, recipe.Inputs[2]);
                WriteDescriptor(writer, recipe.Inputs[0]);
                WriteDescriptor(writer, recipe.Inputs[1]);
                if (kind == "transform")
                    WriteOutput(writer, recipe.Outputs[0]);
                writer.String(recipe.Block).VarUInt32(recipe.NetworkId);
                list.Add((recipe.NetworkId, writer.ToArray()));
            }
        }
        ById = byIdTemp.ToFrozenDictionary();
        _nextAddedId = next;
        Count = ById.Count;
    }

    public static ReadOnlySpan<Recipe> ByResult(string itemName) => (Recipe[])
        [.. (ByResultItem.GetValueOrDefault(itemName) ?? []).Concat(Added.Values.Where(r => r.Outputs.Any(o => o.Type.Name == itemName))).Where(r => !IsRemoved(r))];

    // Each recipe as sent, the plugins' ones after the vanilla ones: one can be left out (Remove).
    private static readonly List<(uint Id, byte[] Body)> Shaped = [], Shapeless = [], ShulkerBoxes = [], Transforms = [], Trims = [];
    private static readonly byte[] Multi;

    private static readonly Dictionary<uint, Recipe> Added = []; // recipes of plugins (AntaCore's chests and chest upgrades...)
    private static readonly HashSet<uint> Removed = [];
    private static uint _nextAddedId;
    private static byte[]? _packet;

    /// <summary>CraftingData packet with every recipe, plugins' included; send once at spawn.</summary>
    public static byte[] CraftingDataPacket => _packet ??= BuildPacket();

    private static byte[] BuildPacket()
    {
        var w = new BedrockWriter().VarUInt32(CraftingDataId);
        void Write(List<(uint Id, byte[] Body)> recipes)
        {
            var kept = recipes.Where(r => !Removed.Contains(r.Id)).ToList();
            w.VarUInt32((uint)kept.Count);
            foreach (var (_, body) in kept)
                w.Bytes(body);
        }
        Write(Shaped);
        Write(Shapeless);
        w.Bytes(Multi);
        Write(ShulkerBoxes);
        w.VarUInt32(0).VarUInt32(0); // chemistry
        Write(Transforms);
        Write(Trims);
        return w.Bytes(Brewing.RecipeLists()).VarUInt32(0) // potions, potion containers, material reducers
            .Bool(true).ToArray(); // clear recipes
    }

    /// <summary>
    /// Takes away the recipes (vanilla or added; crafting, furnaces, stonecutter, smithing) that <paramref name="match"/>
    /// accepts: no longer shown, made or smelted. Before players join (plugins' OnEnable), like <see cref="AddShaped"/>.
    /// </summary>
    /// <returns>How many were removed.</returns>
    public static int Remove(Func<Recipe, bool> match)
    {
        var gone = All.Where(match).Select(r => r.NetworkId).ToList();
        Removed.UnionWith(gone);
        _packet = null;
        return gone.Count;
    }

    internal static bool IsRemoved(Recipe recipe) => Removed.Contains(recipe.NetworkId);

    /// <summary>
    /// Adds a shaped crafting table recipe, as PocketMine's ShapedRecipe: <paramref name="pattern"/> rows ("AAA", "ABA",
    /// "AAA"), each letter an item name of <paramref name="key"/> ("tag:minecraft:planks" for an item tag), a space
    /// for an empty cell. <paramref name="block"/> is the table that crafts it: "crafting_table" (vanilla tables and
    /// the inventory), or the crafting tag of a custom table (<see cref="Custom.Blocks.CustomBlockBuilder.WithCraftingTable"/>).
    /// Add recipes before players join (plugins' OnEnable): the recipe list is sent at spawn.
    /// </summary>
    /// <exception cref="ArgumentException">A letter has no item in <paramref name="key"/>.</exception>
    public static void AddShaped(string[] pattern, IReadOnlyDictionary<char, string> key, ItemStack output, string block = "crafting_table")
    {
        var width = pattern.Max(row => row.Length);
        var inputs = new List<Ingredient>();
        foreach (var row in pattern)
            for (var column = 0; column < width; column++)
            {
                var letter = column < row.Length ? row[column] : ' ';
                if (letter == ' ')
                    inputs.Add(new Ingredient("minecraft:air", 0, "", 0));
                else if (!key.TryGetValue(letter, out var item))
                    throw new ArgumentException($"No item for '{letter}' in the recipe of {output.Type.Name}.", nameof(key));
                else
                    inputs.Add(item.StartsWith("tag:") ? new Ingredient("", 0, item[4..], 1) : new Ingredient(item, Ingredient.AnyMeta, "", 1));
            }
        var recipe = new Recipe(_nextAddedId++, inputs, [output], block) { Width = width };
        Added[recipe.NetworkId] = recipe;
        var writer = new BedrockWriter().String(RecipeId(recipe.NetworkId)).VarInt32(width).VarInt32(pattern.Length);
        WriteRecipeBody(writer, AsSent(recipe), 0, shapedSymmetry: true);
        Shaped.Add((recipe.NetworkId, writer.ToArray()));
        _packet = null;
    }

    /// <summary>
    /// Adds a shapeless recipe: each item of <paramref name="ingredients"/> as many times as its count, in any cells
    /// of the grid (9 at most), for the table <paramref name="block"/> (see <see cref="AddShaped"/>).
    /// </summary>
    /// <exception cref="ArgumentException">More than 9 items.</exception>
    public static void AddShapeless(IReadOnlyDictionary<string, int> ingredients, ItemStack output, string block = "crafting_table")
    {
        var inputs = ingredients.SelectMany(i => Enumerable.Repeat(
            i.Key.StartsWith("tag:") ? new Ingredient("", 0, i.Key[4..], 1) : new Ingredient(i.Key, Ingredient.AnyMeta, "", 1), i.Value)).ToList();
        if (inputs.Count is 0 or > 9)
            throw new ArgumentException($"A shapeless recipe takes 1 to 9 items, not {inputs.Count} ({output.Type.Name}).", nameof(ingredients));
        var recipe = new Recipe(_nextAddedId++, inputs, [output], block);
        Added[recipe.NetworkId] = recipe;
        var writer = new BedrockWriter().String(RecipeId(recipe.NetworkId));
        WriteRecipeBody(writer, AsSent(recipe), 0, shapedSymmetry: false);
        Shapeless.Add((recipe.NetworkId, writer.ToArray()));
        _packet = null;
    }

    // The client shows a custom table's recipes only as "crafting_table" ones (it opens the table the server opened as a
    // plain crafting table, its tags unused): they go out so, and the server checks the table (PlayerInventory Craft).
    private static Recipe AsSent(Recipe recipe) => recipe.Block == "crafting_table" ? recipe : recipe with { Block = "crafting_table" };

    private static string RecipeId(uint networkId) => $"bedrokia:recipe_{networkId}";

    public const uint TrimDataId = 302;

    /// <summary>
    /// Armour trim patterns and materials (Dragonfly session/player.go sendArmourTrimData, MIT). Without it the
    /// client treats every armour piece as unknown and refuses to craft armour (red result slot).
    /// </summary>
    public static byte[] TrimDataPacket => _trimDataPacket ??= BuildTrimData();
    private static byte[]? _trimDataPacket;

    private static readonly string[] TrimPatterns = ["sentry", "vex", "wild", "coast", "dune", "wayfinder", "raiser", "shaper", "host", "ward",
            "silence", "tide", "snout", "rib", "eye", "spire", "flow", "bolt"];
    private static readonly (string Material, string Colour, string Item)[] TrimMaterials =
        [
            ("amethyst", "§u", "amethyst_shard"), ("copper", "§n", "copper_ingot"), ("diamond", "§s", "diamond"),
            ("emerald", "§q", "emerald"), ("gold", "§p", "gold_ingot"), ("iron", "§i", "iron_ingot"),
            ("lapis", "§t", "lapis_lazuli"), ("netherite", "§j", "netherite_ingot"), ("quartz", "§h", "quartz"),
            ("resin", "§v", "resin_brick"), ("redstone", "§m", "redstone"),
        ];

    /// <summary>What a smithing table makes: the base item, its enchantments and name kept, upgraded or trimmed.</summary>
    public static ItemStack SmithingResult(Recipe recipe, ItemStack input, ItemStack addition, ItemStack template)
    {
        if (recipe.Outputs.Count > 0)
            return new ItemStack(recipe.Outputs[0].Type, 1, input.Meta, recipe.Outputs[0].BlockRuntimeId, input.Nbt);
        var material = TrimMaterials.First(m => "minecraft:" + m.Item == addition.Type.Name).Material;
        var pattern = TrimPatterns.First(p => template.Type.Name == $"minecraft:{p}_armor_trim_smithing_template");
        var nbt = input.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(input.Nbt);
        nbt["Trim"] = new OrderedDictionary<string, object> { ["Material"] = material, ["Pattern"] = pattern };
        return new ItemStack(input.Type, 1, input.Meta, input.BlockRuntimeId, nbt);
    }

    private static byte[] BuildTrimData()
    {
        var w = new BedrockWriter().VarUInt32(TrimDataId).VarUInt32((uint)TrimPatterns.Length);
        foreach (var pattern in TrimPatterns)
            w.String($"minecraft:{pattern}_armor_trim_smithing_template").String(pattern);
        w.VarUInt32((uint)TrimMaterials.Length);
        foreach (var (material, colour, item) in TrimMaterials)
            w.String(material).String(colour).String("minecraft:" + item);
        return w.ToArray();
    }

    public static int Count { get; }

    public static Recipe? ByNetworkId(uint id) => Removed.Contains(id) ? null : ById.GetValueOrDefault(id) ?? Added.GetValueOrDefault(id);

    private static readonly FrozenSet<uint> MultiIds;

    /// <summary>A "multi" recipe (fireworks, map copies...): its result comes from <see cref="SpecialRecipes"/>.</summary>
    public static bool IsMulti(uint id) => MultiIds.Contains(id);

    public static IEnumerable<Recipe> All => ById.Values.Concat(Added.Values).Where(r => !IsRemoved(r));

    internal static IEnumerable<string> TagItems(string tag) => Tags.GetValueOrDefault(tag) ?? [];

    internal static bool TagContains(string tag, string item) => Tags.TryGetValue(tag, out var items) && items.Contains(item);

    // Inputs, outputs, uuid, block, priority, [assume symmetry], unlock requirement, network id.
    private static void WriteRecipeBody(BedrockWriter w, Recipe recipe, int priority, bool shapedSymmetry)
    {
        w.VarUInt32((uint)recipe.Inputs.Count);
        foreach (var input in recipe.Inputs)
            WriteDescriptor(w, input);
        w.VarUInt32((uint)recipe.Outputs.Count);
        foreach (var output in recipe.Outputs)
        {
            WriteOutput(w, output);
        }
        w.Uuid(Guid.Empty).String(recipe.Block).VarInt32(priority);
        if (shapedSymmetry)
            w.Bool(true);
        // Unlock requirement present, context "always unlocked" (1), so no ingredient list.
        w.Bool(true).VarInt32(1).Bool(false).VarUInt32(recipe.NetworkId);
    }

    private static void WriteOutput(BedrockWriter w, ItemStack output)
    {
        w.VarInt32(output.Type.RuntimeId).UInt16((ushort)output.Count).VarUInt32((ushort)output.Meta)
            .VarInt32(unchecked((int)output.BlockRuntimeId));
        Items.WriteUserData(w, output.Nbt, output.Type.RuntimeId == Items.ShieldRuntimeId);
    }

    // gophertunnel Writer.ItemDescriptorCount: variant (capped at 1), type name, descriptor, [aux], count.
    private static void WriteDescriptor(BedrockWriter w, Ingredient input)
    {
        if (input.Empty)
            w.VarUInt32(0).VarInt32(short.MaxValue);
        else if (input.Tag.Length > 0)
            w.VarUInt32(1).String("item_tag").String(input.Tag).VarInt32(short.MaxValue);
        else
            w.VarUInt32(1).String("name").String(input.Name).VarInt32(input.Meta);
        w.VarInt32(input.Count);
    }

    private static Recipe? Parse(OrderedDictionary<string, object> entry, uint networkId, bool needsOutput = true)
    {
        var inputs = new List<Ingredient>();
        foreach (var raw in List(entry, "input"))
        {
            var input = (OrderedDictionary<string, object>)raw;
            var name = Str(input, "name");
            var tag = Str(input, "tag");
            if (name.Length > 0 && Items.ByName(name) is null)
                return null;
            inputs.Add(new Ingredient(name, Int(input, "meta"), tag, Int(input, "count")));
        }
        var outputs = new List<ItemStack>();
        foreach (var raw in List(entry, "output"))
        {
            var output = (OrderedDictionary<string, object>)raw;
            if (Items.ByName(Str(output, "name")) is not { } type)
                return null;
            var block = Blocks.ByName(type.Name);
            if (output.TryGetValue("block", out var state) && state is OrderedDictionary<string, object> { Count: > 0 } s
                && s.TryGetValue("states", out var states) && states is OrderedDictionary<string, object> values)
                block = Blocks.ByKey(new BlockType(0, Str(s, "name"), values).Key) ?? block;
            var nbt = output.TryGetValue("data", out var data) ? data as OrderedDictionary<string, object> : null;
            outputs.Add(new ItemStack(type, Math.Max(1, Int(output, "count")), (short)Int(output, "meta"), block?.NetworkId ?? 0,
                nbt is { Count: > 0 } ? nbt : null));
        }
        return outputs.Count == 0 && needsOutput ? null : new Recipe(networkId, inputs, outputs, Str(entry, "block"));
    }

    private static IEnumerable<object> List(OrderedDictionary<string, object> c, string key) =>
        c.TryGetValue(key, out var v) && v is NbtList list ? list.Values : [];

    private static string Str(OrderedDictionary<string, object> c, string key) =>
        c.TryGetValue(key, out var v) && v is string s ? s : "";

    private static int Int(OrderedDictionary<string, object> c, string key) =>
        c.TryGetValue(key, out var v) && v is IConvertible ? Convert.ToInt32(v) : 0;

    private static FrozenDictionary<string, FrozenSet<string>> LoadTags()
    {
        var tags = JsonSerializer.Deserialize<Dictionary<string, string[]>>(Resource("item_tags.json")) ?? [];
        return tags.ToFrozenDictionary(t => t.Key, t => t.Value.ToFrozenSet());
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(Recipes).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"{name} resource is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
