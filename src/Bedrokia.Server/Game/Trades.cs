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
using System.Text.Json.Serialization;
using Bedrokia.Protocol;

namespace Bedrokia.Server.Game;

/// <summary>One offer of a villager or wandering trader, saved with it.</summary>
public sealed class TradeOffer
{
    public required List<PlayerData.SavedStack> BuyA { get; init; }
    public List<PlayerData.SavedStack>? BuyB { get; init; }
    public required List<PlayerData.SavedStack> Sell { get; init; }
    public int MaxUses { get; init; }
    public int Experience { get; init; }
    public float Multiplier { get; init; }
    public int Uses { get; set; }
    public int Demand { get; set; }

    [JsonIgnore] public ItemStack? First => Entities.Mob.LoadStack(BuyA);
    [JsonIgnore] public ItemStack? Second => Entities.Mob.LoadStack(BuyB);
    [JsonIgnore] public ItemStack? Result => Entities.Mob.LoadStack(Sell);

    /// <summary>What the first item costs now: it rises when the offer keeps selling out.</summary>
    public int Price(ItemStack first) =>
        Math.Clamp(first.Count + Math.Max(0, (int)Math.Floor(first.Count * Demand * Multiplier)), 1, first.MaxCount);
}

/// <summary>Trade tables (Data/trades.tsv) and what the trade window gets. NBT as Geyser (MIT) sends it, JavaMerchantOffersTranslator.java.</summary>
public static class Trades
{
    public const int MaxLevel = 5;

    /// <summary>Trade experience needed for each level.</summary>
    public static readonly int[] LevelExperience = [0, 10, 70, 150, 250];

    private static readonly ILookup<(string, int), string[]> Table = Loot.Rows("trades.tsv").ToLookup(r => (r[0], int.Parse(r[1])));

    /// <summary>The offers a profession gains at a level.</summary>
    public static List<TradeOffer> Pick(string profession, int level, Random random)
    {
        var offers = new List<TradeOffer>();
        foreach (var group in Table[(profession, level)].GroupBy(r => r[2]))
        {
            var rows = group.ToArray();
            var kept = int.Parse(rows[0][3]);
            if (kept >= 0)
                random.Shuffle(rows);
            foreach (var row in kept < 0 ? rows : rows.Take(kept))
            {
                if (Loot.Make(row[7], random) is not { } first || Loot.Make(row[9], random) is not { } sell)
                    continue;
                if (row[9].StartsWith("book#book") && Enchanting.Of(sell) is [var (id, power), ..])
                {
                    // An enchanted book: 2 to 6 emeralds, plus 3 to 12 per level, twice as much for a treasure.
                    var price = 2 + random.Next(5) + power * (3 + random.Next(10));
                    first.SetCount(Math.Min(64, Enchanting.ById(id)!.Treasure ? price * 2 : price));
                }
                offers.Add(new TradeOffer
                {
                    BuyA = Entities.Mob.SaveStack(first)!, BuyB = row[8] == "" ? null : Entities.Mob.SaveStack(Loot.Make(row[8], random)),
                    Sell = Entities.Mob.SaveStack(sell)!, Experience = int.Parse(row[4]), MaxUses = int.Parse(row[5]),
                    Multiplier = float.Parse(row[6], CultureInfo.InvariantCulture),
                });
            }
        }
        return offers;
    }

    /// <summary>The "Offers" of the UpdateTrade packet.</summary>
    /// <param name="level">1 to 5.</param>
    /// <param name="progress">False for a trader without levels.</param>
    public static OrderedDictionary<string, object> OffersNbt(IReadOnlyList<TradeOffer> offers, int level, bool progress)
    {
        var recipes = offers.Select((offer, i) =>
        {
            var (first, second) = (offer.First, offer.Second);
            var recipe = Recipe(offer.MaxUses, offer.Experience, offer.Multiplier, first?.Count ?? 0, second?.Count ?? 0, offer.Demand, level - 1, offer.Uses, 1);
            recipe["netId"] = i + 1; // what the client sends back as the recipe
            recipe["buyA"] = Item(first, first is null ? 0 : offer.Price(first));
            recipe["buyB"] = Item(second, second?.Count ?? 0);
            recipe["sell"] = Item(offer.Result, offer.Result?.Count ?? 0);
            return (object)recipe;
        }).ToList();
        if (progress && level < MaxLevel) // a hidden offer of a last tier: without it the experience bar is wrong
            recipes.Add(Recipe(0, 0, 0, 0, 0, 0, 5, 0, 0));
        return new()
        {
            ["Recipes"] = new NbtList(Nbt.Compound, recipes),
            ["TierExpRequirements"] = new NbtList(Nbt.Compound,
                [.. LevelExperience.Select((xp, i) => (object)new OrderedDictionary<string, object> { [i.ToString(CultureInfo.InvariantCulture)] = xp })]),
        };
    }

    private static OrderedDictionary<string, object> Recipe(int maxUses, int xp, float multiplier, int countA, int countB, int demand, int tier, int uses, byte reward) => new()
    {
        ["maxUses"] = maxUses, ["traderExp"] = xp, ["priceMultiplierA"] = multiplier, ["priceMultiplierB"] = 0f, ["buyCountA"] = countA, ["buyCountB"] = countB,
        ["demand"] = demand, ["tier"] = tier, ["uses"] = uses, ["rewardExp"] = reward,
    };

    private static OrderedDictionary<string, object> Item(ItemStack? stack, int count)
    {
        var item = new OrderedDictionary<string, object>();
        if (stack is null)
            return item;
        item["Count"] = (byte)count;
        item["Damage"] = stack.Meta;
        item["Name"] = stack.Type.Name;
        if (stack.Nbt is { Count: > 0 } nbt)
            item["tag"] = nbt;
        return item;
    }

    /// <summary>UpdateTrade (packet 80): opens the trade window. Layout from gophertunnel (MIT) packet/update_trade.go.</summary>
    internal static byte[] UpdateTrade(byte window, byte type, long villager, long player, string title, int level, OrderedDictionary<string, object> offers) =>
        new BedrockWriter().VarUInt32(80).Byte(window).Byte(type).VarInt32(0).VarInt32(level - 1).VarInt64(villager).VarInt64(player)
            .String(title).Bool(true).Bool(true).Bytes(Nbt.Write(offers, network: true)).ToArray();
}
