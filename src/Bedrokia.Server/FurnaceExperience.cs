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

namespace Bedrokia.Server;

/// <summary>
/// The experience of furnaces: earned for each item smelted, kept by the furnace (its "StoredXPInt", as Dragonfly's, MIT,
/// block/smelter.go) and dropped when a player takes the result or the furnace is broken.
/// </summary>
public sealed partial class BedrokiaServer
{
    private const string StoredExperience = "StoredXPInt";

    private static void EarnFurnaceExperience(BlockEntity furnace, string result)
    {
        var experience = Smelting.Experience(result);
        var earned = (int)experience;
        if (Random.Shared.NextDouble() < experience - earned)
            earned++;
        if (earned > 0)
            furnace.Data[StoredExperience] = (short)Math.Min(short.MaxValue, Convert.ToInt32(furnace.Data.GetValueOrDefault(StoredExperience, (short)0)) + earned);
    }

    /// <summary>Drops the experience a furnace holds, once.</summary>
    internal void PayFurnaceExperience(BlockEntity furnace, double x, double y, double z, World world)
    {
        if (furnace.Data.Remove(StoredExperience, out var stored))
            DropExperience(Convert.ToInt32(stored), x, y, z, world);
    }
}
