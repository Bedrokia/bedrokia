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

using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

// Villagers: job blocks, offers, levels and restocks; wandering traders; piglins bartering for gold.
// Values from bedrock-samples (villager_v2.json, piglin.json) and minecraft.wiki/w/Trading.
public sealed partial class MobManager
{
    private const int JobRange = 8, JobHeight = 2, RestockDelay = 2400, RestocksPerDay = 2, AdmireTicks = 160, NitwitVariant = 14;

    // Job block → (trade table, name shown, variant of villager_v2).
    private static readonly Dictionary<string, (string Table, string Title, int Variant)> Jobs = new()
    {
        ["composter"] = ("farmer", "Farmer", 1), ["barrel"] = ("fisherman", "Fisherman", 2), ["loom"] = ("shepherd", "Shepherd", 3),
        ["fletching_table"] = ("fletcher", "Fletcher", 4), ["lectern"] = ("librarian", "Librarian", 5),
        ["cartography_table"] = ("cartographer", "Cartographer", 6), ["brewing_stand"] = ("cleric", "Cleric", 7),
        ["blast_furnace"] = ("armorer", "Armorer", 8), ["grindstone"] = ("weapon_smith", "Weaponsmith", 9),
        ["smithing_table"] = ("tool_smith", "Toolsmith", 10), ["smoker"] = ("butcher", "Butcher", 11),
        ["cauldron"] = ("leather_worker", "Leatherworker", 12), ["stonecutter_block"] = ("stone_mason", "Mason", 13),
    };

    private static (string Table, string Title, int Variant)? JobAt(World world, int x, int y, int z) =>
        world.GetBlock(x, y, z) is { } block && block.Name.StartsWith("minecraft:") && Jobs.TryGetValue(block.Name["minecraft:".Length..], out var job)
            ? job : null;

    // Every 5 seconds for each villager: finds or loses its job block, and restocks.
    // ponytail: it takes a job block within 8 blocks and restocks near it without walking there; add a schedule when villagers get one.
    private void Work(Mob mob)
    {
        var state = mob.State;
        var world = mob.World!;
        if (mob.Baby || mob.Variant == NitwitVariant || mob.Dead)
            return;
        if (state.Job is [var jx, var jy, var jz])
        {
            if (world.LoadedChunk(jx >> 4, jz >> 4) is null)
                return;
            if (JobAt(world, jx, jy, jz)?.Table == state.Profession)
            {
                Restock(mob);
                return;
            }
            state.Job = null;
            if (state.TradeExperience == 0) // who has traded keeps its trade for good
            {
                state.Profession = null;
                state.Offers = [];
                mob.Variant = 0;
                Broadcast(mob, mob.DataPacket());
            }
        }
        int mx = (int)Math.Floor(mob.X), my = (int)Math.Floor(mob.Y), mz = (int)Math.Floor(mob.Z);
        for (var y = my - JobHeight; y <= my + JobHeight; y++)
        for (var x = mx - JobRange; x <= mx + JobRange; x++)
        for (var z = mz - JobRange; z <= mz + JobRange; z++)
        {
            if (JobAt(world, x, y, z) is not { } job || state.Profession is { } own && own != job.Table
                || _mobs.Any(m => m.World == world && m.State.Job is [var ox, var oy, var oz] && (ox, oy, oz) == (x, y, z)))
                continue;
            if (state.Profession is null)
            {
                if (server.Events.HasVillagerProfession && !server.Events.OnVillagerProfession(new VillagerProfessionEvent((ulong)mob.EntityId, job.Table, new BlockPos(x, y, z))))
                    return;
                state.Profession = job.Table;
                state.Level = 1;
                state.Offers = Trades.Pick(job.Table, 1, _random);
                mob.Variant = job.Variant;
                mob.Persistent = true;
                Broadcast(mob, mob.DataPacket());
            }
            state.Job = [x, y, z];
            return;
        }
    }

    private void Restock(Mob mob)
    {
        var (state, now) = (mob.State, mob.World!.Time);
        if (state.RestockDay != now / 24000)
            (state.RestockDay, state.Restocks) = (now / 24000, 0);
        if (mob.Trader is not null || state.Restocks >= RestocksPerDay || state.Offers.All(o => o.Uses == 0) || now % 24000 > 12000
            || state.Restocks > 0 && now - state.RestockedAt is >= 0 and < RestockDelay)
            return;
        state.Restocks++;
        state.RestockedAt = now;
        foreach (var offer in state.Offers)
        {
            offer.Demand = Math.Max(0, offer.Demand + 2 * offer.Uses - offer.MaxUses);
            offer.Uses = 0;
        }
    }

    internal void LevelUp(Mob mob)
    {
        var state = mob.State;
        mob.Trader = null;
        while (state.Profession is { } job && mob.Kind == MobKind.Villager && state.Level < Trades.MaxLevel && state.TradeExperience >= Trades.LevelExperience[state.Level])
        {
            if (server.Events.HasVillagerLevelUp && !server.Events.OnVillagerLevelUp(new VillagerLevelUpEvent((ulong)mob.EntityId, state.Level + 1, job)))
                return;
            state.Level++;
            state.Offers.AddRange(Trades.Pick(job, state.Level, _random));
        }
    }

    // Opens the trade window; a piglin takes the gold ingot in hand.
    private bool InteractTrader(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        if (mob.Kind == MobKind.Piglin && name == "minecraft:gold_ingot" && CanBarter(mob))
        {
            Admire(mob, player.HeldItem!.Split(1));
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        var trader = mob.Kind == MobKind.WanderingTrader;
        if (!trader && mob.Kind != MobKind.Villager || mob.Baby || name is "minecraft:name_tag")
            return false;
        var state = mob.State;
        if (trader && state.Offers.Count == 0)
        {
            state.Level = 1;
            state.Offers = Trades.Pick("wandering_trader", 1, _random);
            mob.Persistent = true;
        }
        if (state.Offers.Count == 0 || mob.Trader is { } other && other != player && other.TradingWith == mob)
            return false;
        player.OpenTrade(mob, trader ? "Wandering Trader" : Jobs.Values.First(j => j.Table == state.Profession).Title, progress: !trader);
        mob.Trader = player;
        return true;
    }

    // --- Bartering ---

    private static bool CanBarter(Mob mob) => !mob.Baby && !mob.Dead && mob.Carried is null;

    private void Admire(Mob mob, ItemStack gold)
    {
        mob.Carried = gold;
        mob.AdmireTicks = AdmireTicks;
        mob.Persistent = true;
        Broadcast(mob, InventoryPackets.MobEquipment(mob.EntityId, gold, 0, 0));
    }

    // Each tick: the gold it looks at becomes what it gives; otherwise it picks up an ingot thrown at its feet.
    private void Barter(Mob mob, long tick)
    {
        var world = mob.World!;
        if (mob.Carried is not null)
        {
            if (--mob.AdmireTicks > 0)
                return;
            mob.Carried = null;
            Broadcast(mob, InventoryPackets.MobEquipment(mob.EntityId, GoldenSword.Value, 0, 0));
            foreach (var stack in Loot.Roll("piglin_barter", _random))
                server.DropItem(stack, (float)mob.X, (float)mob.Y + 1.2f, (float)mob.Z, world: world);
            return;
        }
        if ((tick + mob.EntityId) % 10 == 0 && CanBarter(mob) && PickUpOne(mob, tick, n => n == "minecraft:gold_ingot") is { } gold)
            Admire(mob, gold);
    }

    // One of the items lying at its feet that it wants, taken from the ground; null: none.
    private ItemStack? PickUpOne(Mob mob, long tick, Func<string, bool> wanted)
    {
        var world = mob.World!;
        if (world.DroppedItems.InChunk((int)Math.Floor(mob.X) >> 4, (int)Math.Floor(mob.Z) >> 4) is not { Count: > 0 } items)
            return null;
        var item = items.FirstOrDefault(i => wanted(i.Stack.Type.Name) && tick - i.SpawnTick >= DroppedItems.PickupDelayTicks
            && Math.Abs(i.X - mob.X) < 1.5 && Math.Abs(i.Z - mob.Z) < 1.5 && Math.Abs(i.Y - mob.Y) < 1.5);
        if (item is null)
            return null;
        world.DroppedItems.Remove(item);
        server.BroadcastIn(world, Bedrokia.Protocol.Packets.RemoveActor(item.EntityId));
        if (item.Stack.Count > 1)
            server.DropItem(item.Stack.Split(item.Stack.Count - 1), item.X, item.Y, item.Z, world: world);
        return item.Stack.Split(1);
    }
}
