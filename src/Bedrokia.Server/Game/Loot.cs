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

using System.Globalization;
using Bedrokia.Protocol;

namespace Bedrokia.Server.Game;

/// <summary>
/// Random items: the loot tables of Data/loot.tsv, and the item notation it shares with Data/trades.tsv:
/// name:meta*min-max#function, several choices split by "|". The facts come from Mojang/bedrock-samples.
/// </summary>
public static class Loot
{
    private sealed record Entry(int Pool, string Rolls, int Chance, int Weight, string Item);

    private static readonly Dictionary<string, List<Entry>> Tables = Rows("loot.tsv")
        .GroupBy(r => r[0]).ToDictionary(t => t.Key, t => t.Select(r => new Entry(int.Parse(r[1]), r[2], int.Parse(r[3]), int.Parse(r[4]), r[5])).ToList());

    internal static IEnumerable<string[]> Rows(string resource)
    {
        using var reader = new StreamReader(typeof(Loot).Assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l[0] != '#').Select(l => l.TrimEnd('\r').Split('\t')).ToList();
    }

    /// <summary>What a table gives this time.</summary>
    public static List<ItemStack> Roll(string table, Random random)
    {
        var result = new List<ItemStack>();
        foreach (var pool in Tables[table].GroupBy(e => e.Pool))
        {
            if (random.Next(100) >= pool.First().Chance)
                continue;
            for (var rolls = Between(pool.First().Rolls, random); rolls > 0; rolls--)
            {
                var left = random.Next(pool.Sum(e => e.Weight));
                var item = pool.First(e => (left -= e.Weight) < 0).Item;
                if (item[0] == '@')
                    result.AddRange(Roll(item[1..], random));
                else if (Make(item, random) is { } stack)
                    result.Add(stack);
            }
        }
        return result;
    }

    /// <summary>An item from its notation; null when this version has no such item.</summary>
    public static ItemStack? Make(string notation, Random random)
    {
        var choices = notation.Split('|');
        var parts = choices[random.Next(choices.Length)].Split('#');
        var (named, count) = parts[0].Split('*') is [var n, var c] ? (n, Between(c, random)) : (parts[0], 1);
        var (name, meta) = named.Split(':') is [var a, var m] ? (a, short.Parse(m)) : (named, (short)0);
        foreach (var aux in parts.Skip(1).Where(p => p.StartsWith("aux")))
            meta = (short)Between(aux[3..], random);
        if (count == 0 || ItemStack.Of(name, count) is not { } stack)
            return null;
        if (meta != 0)
            stack = new ItemStack(stack.Type, count, meta, stack.BlockRuntimeId, stack.Nbt);
        foreach (var function in parts.Skip(1))
        {
            if (function.StartsWith("levels")) // as an enchanting table would at this level ("t", treasure allowed: ignored)
                stack = Enchanting.With(stack, Enchanting.Pick(random, name, Enchanting.Enchantability(stack), Between(function[6..].TrimEnd('t'), random)));
            else if (function.StartsWith("book"))
            {
                var names = function[4..].Split(',', StringSplitOptions.RemoveEmptyEntries);
                var kinds = Enchanting.All.Where(e => names.Length > 0 ? names.Contains(e.Name) : e.Id <= 36 && e.Name != "soul_speed").ToList();
                var kind = kinds[random.Next(kinds.Count)];
                stack = Enchanting.With(stack, [(kind.Id, random.Next(kind.MaxLevel) + 1)]);
            }
            else if (function.StartsWith("ench"))
            {
                var digits = function.IndexOfAny([.. "0123456789"]);
                stack = Enchanting.With(stack, [(Enchanting.ByName(function[4..digits])!.Id, Between(function[digits..], random))]);
            }
            else if (function.StartsWith("wear")) // percentage of the durability left
                stack = stack.WithDamage(stack.MaxDurability * (100 - Between(function[4..], random)) / 100);
            else if (function == "dye")
                stack = new ItemStack(stack.Type, count, 0, 0, new OrderedDictionary<string, object> { ["customColor"] = random.Next(0x1000000) | unchecked((int)0xFF000000) });
        }
        return stack;
    }

    private static int Between(string range, Random random) =>
        range.Split('-') is [var min, var max] ? random.Next(int.Parse(min), int.Parse(max) + 1) : int.Parse(range, CultureInfo.InvariantCulture);
}
