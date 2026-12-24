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

using Bedrokia.Server.Game;

namespace Bedrokia.Server.Entities;

/// <summary>What only some mobs have, saved as it is in entities.json. New fields need a default: old saves lack them.</summary>
public sealed class MobState
{
    /// <summary>Copper golem: 0 clean, 1 exposed, 2 weathered, 3 oxidized; the ticks before the next stage.</summary>
    public int Oxidation { get; set; }
    public bool Waxed { get; set; }
    public int OxidizeTicks { get; set; }

    /// <summary>Villager: its trade table, level (1 to 5), experience, job block and offers. A wandering trader has only offers.</summary>
    public string? Profession { get; set; }
    public int Level { get; set; } = 1;
    public int TradeExperience { get; set; }
    public int[]? Job { get; set; }
    public List<TradeOffer> Offers { get; set; } = [];
    public long RestockDay { get; set; }
    public long RestockedAt { get; set; }
    public int Restocks { get; set; }

    /// <summary>A baby given a golden dandelion: it stays one until it gets another.</summary>
    public bool GrowthPaused { get; set; }
}

public sealed partial class Mob
{
    /// <summary>What only this kind of mob has (golems, villagers...).</summary>
    public MobState State { get; internal set; } = new();

    /// <summary>The player whose trade window with it is open.</summary>
    internal Network.BedrockConnection? Trader;

    internal int AdmireTicks;
    internal long DandelionAt; // the tick from which a golden dandelion works again

    /// <summary>What it holds in its hand, taken or given (copper golem), or the block inside a sulfur cube. Dropped when it dies.</summary>
    public ItemStack? Carried { get; internal set; }

    // Values of its synced properties, in the order of ActorProperties; null: none.
    private (uint, int)[]? Properties =>
        Kind == MobKind.CopperGolem ? [(0, ChestUse), (1, 0), (2, State.Oxidation)]
        : Kind == MobKind.SulfurCube ? [(0, Archetype)]
        : null;

    internal static List<PlayerData.SavedStack>? SaveStack(ItemStack? stack) => stack is null ? null : PlayerData.Save(new Inventory(1) { [0] = stack });

    internal static ItemStack? LoadStack(List<PlayerData.SavedStack>? saved)
    {
        if (saved is null)
            return null;
        var one = new Inventory(1);
        PlayerData.Load(one, saved);
        return one[0];
    }
}
