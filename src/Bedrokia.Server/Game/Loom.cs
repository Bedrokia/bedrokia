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

/// <summary>Banner patterns made on a loom (ids and items from Dragonfly banner_pattern_type_register.go, MIT).</summary>
public static class Loom
{
    public const int MaxPatterns = 6;

    private static readonly FrozenSet<string> Free = ("bo mc cr lud rd ld rud gra gru hh hhb vh vhr mr ss bl br tl tr sc bs cs dls drs ls ms rs ts bt tt bts tts").Split(' ').ToFrozenSet();

    private static readonly FrozenDictionary<string, string> NeedsItem = new Dictionary<string, string>
    {
        ["bri"] = "field_masoned", ["cre"] = "creeper", ["cbo"] = "bordure_indented", ["flo"] = "flower", ["moj"] = "mojang",
        ["sku"] = "skull", ["glb"] = "globe", ["pig"] = "piglin", ["flw"] = "flow", ["gus"] = "guster",
    }.ToFrozenDictionary();

    private static readonly string[] Dyes = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "light_gray",
        "cyan", "purple", "blue", "brown", "green", "red", "black"];

    /// <summary>0 white .. 15 black, or -1 when the item is not a dye.</summary>
    public static int DyeIndex(string item) => item.StartsWith("minecraft:") && item.EndsWith("_dye") ? Array.IndexOf(Dyes, item["minecraft:".Length..^"_dye".Length]) : -1;

    /// <summary>One banner with the pattern added in the colour of the dye, or null when the loom refuses.</summary>
    public static ItemStack? Apply(ItemStack? banner, ItemStack? dye, ItemStack? material, string pattern)
    {
        if (banner?.Type.Name != "minecraft:banner" || dye is null || DyeIndex(dye.Type.Name) is not (>= 0 and var colour))
            return null;
        if (!Free.Contains(pattern) && !(NeedsItem.TryGetValue(pattern, out var item) && material?.Type.Name == $"minecraft:{item}_banner_pattern"))
            return null;
        var nbt = banner.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(banner.Nbt);
        var patterns = nbt.GetValueOrDefault("Patterns") is NbtList list ? list.Values.ToList() : [];
        if (patterns.Count >= MaxPatterns)
            return null;
        patterns.Add(new OrderedDictionary<string, object> { ["Pattern"] = pattern, ["Color"] = 15 - colour });
        nbt["Patterns"] = new NbtList(10, [.. patterns]);
        return new ItemStack(banner.Type, 1, banner.Meta, banner.BlockRuntimeId, nbt);
    }
}
