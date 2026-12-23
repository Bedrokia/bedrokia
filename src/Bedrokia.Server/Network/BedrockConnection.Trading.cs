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

using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

public sealed partial class BedrockConnection
{
    private const byte WindowTrade = 9, ContainerTypeTrade = 15;

    /// <summary>The villager or trader whose window is open, or null.</summary>
    internal Mob? TradingWith { get; private set; }

    internal void OpenTrade(Mob mob, string title, bool progress)
    {
        CloseContainer(notifyClient: true);
        TradingWith = mob;
        Inventory.Trader = mob;
        var level = mob.State.Level;
        // Trade tier, highest tier and experience (gophertunnel entity_metadata.go): the level bar of the window.
        Send(EntityPackets.SetInt(mob.EntityId, 101, progress ? level - 1 : 0));
        Send(EntityPackets.SetInt(mob.EntityId, 102, progress ? Trades.MaxLevel - 1 : 0));
        Send(EntityPackets.SetInt(mob.EntityId, 103, mob.State.TradeExperience));
        Send(Trades.UpdateTrade(WindowTrade, ContainerTypeTrade, mob.EntityId, EntityId, mob.NameTag ?? title, level,
            Trades.OffersNbt(mob.State.Offers, level, progress)));
    }

    // Called by CloseContainer. The villager gains its level here, as in vanilla: never under an open window.
    private void CloseTrade(bool notifyClient)
    {
        if (TradingWith is not { } mob)
            return;
        TradingWith = null;
        Inventory.Trader = null;
        if (notifyClient)
            CloseWindowFromServer(WindowTrade, ContainerTypeTrade);
        _server.Mobs.LevelUp(mob);
    }
}
