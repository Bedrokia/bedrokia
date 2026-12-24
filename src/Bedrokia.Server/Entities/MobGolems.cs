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
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    // Copper golem: what the client shows it doing at a chest (0 nothing, 1 take, 2 take failed, 3 put, 4 put failed).
    internal int ChestUse;
    internal int ChestTicks, ChestPause;
    internal (int X, int Y, int Z)? ChestGoal;
    internal readonly HashSet<(int, int, int)> ChestsSeen = [];
}

// Golems made by players: the copper golem's work and rust, repairs and shearing. Values from bedrock-samples' copper_golem.json.
public sealed partial class MobManager
{
    private const int ChestSearchX = 32, ChestSearchY = 8, ChestStopTicks = 60, ChestIdleTicks = 140, ChestWalkTicks = 400, ChestsRemembered = 10;

    private static bool IsGolem(MobKind kind) => kind == MobKind.IronGolem || kind == MobKind.SnowGolem || kind == MobKind.CopperGolem;

    // Takes up to 16 of an item from a copper chest and puts them in a wooden chest that is empty or holds the same.
    private bool SortChests(Mob mob, double speed)
    {
        if (mob.ChestPause > 0)
        {
            mob.ChestPause--;
            return false;
        }
        var world = mob.World!;
        if (mob.ChestGoal is not var (x, y, z))
        {
            mob.ChestGoal = mob.ChestsSeen.Count < ChestsRemembered ? NearestChest(mob) : null;
            mob.ChestTicks = 0;
            if (mob.ChestGoal is null)
            {
                mob.ChestsSeen.Clear();
                mob.ChestPause = ChestIdleTicks;
            }
            return false;
        }
        var stopped = mob.ChestUse != 0;
        if (!IsGolemChest(world, x, y, z, wooden: mob.Carried is not null) || !stopped && ++mob.ChestTicks > ChestWalkTicks)
        {
            Leave();
            return true;
        }
        if (!stopped)
        {
            if (Distance2(mob, x + 0.5, z + 0.5) > 1.8 * 1.8 || mob.Y - y is < -1.5 or > 2.5)
            {
                // It walks to the cell in front of the chest.
                var (fx, fz) = world.GetBlock(x, y, z)!.States.GetValueOrDefault("minecraft:cardinal_direction") switch
                {
                    "north" => (0, -1), "east" => (1, 0), "west" => (-1, 0), _ => (0, 1),
                };
                MoveTowards(mob, x + fx + 0.5, y, z + fz + 0.5, speed, pathfind: true);
                // A path that was just searched and ends elsewhere: out of reach, on to the next chest.
                if (mob.PathTicks == 20)
                {
                    var end = mob.Path is { Count: > 0 } path ? path[^1] : ((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y + AlmostFull), (int)Math.Floor(mob.Z));
                    if (Math.Abs(end.Item1 - x - fx) > 1 || Math.Abs(end.Item3 - z - fz) > 1 || Math.Abs(end.Item2 - y) > 1)
                        Leave();
                }
                return true;
            }
            mob.ChestTicks = ChestStopTicks;
            var works = Works(world.ContainerItems(x, y, z)!);
            ShowChestUse(mob, mob.Carried is null ? works ? 1 : 2 : works ? 3 : 4);
            if (!Watched(world, (x, y, z)))
                server.ShowLid(world, (x, y, z), open: true);
        }
        Stop(mob, x + 0.5, z + 0.5);
        if (--mob.ChestTicks > 0)
            return true;
        // The chest is read again: it may have changed during these three seconds.
        var items = world.ContainerItems(x, y, z)!;
        if (Works(items))
        {
            if (mob.Carried is { } held)
            {
                var left = items.Add(held).Remaining;
                mob.Carried = left > 0 ? held.Split(left) : null;
            }
            else
            {
                var slot = Enumerable.Range(0, items.Size).First(s => items[s] is not null);
                var stack = items[slot]!;
                var taken = Math.Min(16, stack.Count);
                mob.Carried = stack.Split(taken);
                stack.SetCount(stack.Count - taken);
                items[slot] = stack; // an empty stack clears the slot
            }
            server.ContainerChanged(world, x, y, z);
            mob.ChestsSeen.Clear();
            Broadcast(mob, InventoryPackets.MobEquipment(mob.EntityId, mob.Carried, 0, 0));
        }
        Leave();
        return true;

        bool Works(Inventory chest) => mob.Carried is { } held
            ? chest.Slots.All(s => s is null) || chest.Slots.Any(s => s is not null && s.Type == held.Type && s.Meta == held.Meta)
              && chest.Slots.Any(s => s is null || s.StacksWith(held) && s.Count < s.MaxCount)
            : chest.Slots.Any(s => s is not null);

        void Leave()
        {
            mob.ChestsSeen.Add(world.ContainerAnchor(x, y, z));
            LeaveChest(mob);
        }
    }

    // A player has it open: its lid is up already, and stays up.
    private bool Watched(World world, (int X, int Y, int Z) at)
    {
        var anchor = world.ContainerAnchor(at.X, at.Y, at.Z);
        return server.Players.Any(p => p.World == world && p.OpenContainerAt == anchor);
    }

    private void ShowChestUse(Mob mob, int use)
    {
        mob.ChestUse = use;
        Broadcast(mob, mob.DataPacket());
    }

    // Done with its chest, or taken away from it (hit, on a lead, turned to a statue).
    private void LeaveChest(Mob mob)
    {
        if (mob.ChestUse != 0)
        {
            ShowChestUse(mob, 0);
            if (mob.ChestGoal is { } at && mob.World is { } world && !Watched(world, at))
                server.ShowLid(world, at, open: false);
        }
        mob.ChestGoal = null;
    }

    private static bool IsGolemChest(World world, int x, int y, int z, bool wooden) =>
        world.GetBlock(x, y, z) is { } block && world.ContainerItems(x, y, z) is not null
        && (wooden ? block.Name is "minecraft:chest" or "minecraft:trapped_chest" : block.Name.EndsWith("copper_chest"));

    private static (int X, int Y, int Z)? NearestChest(Mob mob)
    {
        var world = mob.World!;
        int mx = (int)Math.Floor(mob.X), my = (int)Math.Floor(mob.Y), mz = (int)Math.Floor(mob.Z);
        (int X, int Y, int Z)? best = null;
        var nearest = double.MaxValue;
        for (var cx = (mx - ChestSearchX) >> 4; cx <= (mx + ChestSearchX) >> 4; cx++)
        for (var cz = (mz - ChestSearchX) >> 4; cz <= (mz + ChestSearchX) >> 4; cz++)
        {
            if (world.LoadedChunk(cx, cz) is not { } chunk)
                continue;
            foreach (var (packed, entity) in chunk.BlockEntities)
            {
                if (entity.Id != "Chest")
                    continue;
                var (lx, y, lz) = BlockPos.Unpack(packed);
                int x = (cx << 4) + lx, z = (cz << 4) + lz;
                double dx = x + 0.5 - mob.X, dy = y - mob.Y, dz = z + 0.5 - mob.Z, d = dx * dx + dy * dy + dz * dz;
                if (d < nearest && Math.Abs(x - mx) <= ChestSearchX && Math.Abs(z - mz) <= ChestSearchX && Math.Abs(y - my) <= ChestSearchY
                    && IsGolemChest(world, x, y, z, mob.Carried is not null) && !mob.ChestsSeen.Contains(world.ContainerAnchor(x, y, z)))
                    (best, nearest) = ((x, y, z), d);
            }
        }
        return best;
    }

    // One stage every 7 h to 7 h 40 while its chunk is loaded; once oxidized it soon becomes a statue.
    private void Oxidize(Mob mob)
    {
        var state = mob.State;
        if (state.Waxed)
            return;
        if (state.Oxidation < 3)
        {
            if (state.OxidizeTicks <= 0)
                state.OxidizeTicks = _random.Next(504000, 552001);
            if (--state.OxidizeTicks == 0)
            {
                state.Oxidation++;
                Broadcast(mob, mob.DataPacket());
            }
            return;
        }
        if (_random.NextDouble() < 0.0058)
            Petrify(mob);
    }

    internal bool Petrify(Mob mob)
    {
        var world = mob.World!;
        int x = (int)Math.Floor(mob.X), y = (int)Math.Floor(mob.Y), z = (int)Math.Floor(mob.Z);
        if (world.GetBlock(x, y, z) is not { IsAir: true })
            return false;
        var yaw = ((mob.Yaw % 360) + 540) % 360 - 180;
        var statue = Blocks.Get("oxidized_copper_golem_statue",
            ("minecraft:cardinal_direction", yaw is >= 135 or < -135 ? "north" : yaw < -45 ? "east" : yaw < 45 ? "south" : "west"));
        var entity = BlockEntity.For(statue)!;
        entity.Data["Pose"] = _random.Next(4);
        if (mob.Carried is { } held)
            server.DropItem(held, (float)mob.X, (float)mob.Y + 0.5f, (float)mob.Z, world: world);
        mob.Carried = null;
        LeaveChest(mob);
        server.PlaySound("mob.copper_golem.becoming_statue", mob.X, mob.Y, mob.Z, world);
        Unleash(mob, drop: true);
        Remove(mob, Events.EntityDespawnReason.Removed);
        server.SetBlockAndUpdate(x, y, z, statue, world);
        world.SetBlockEntity(x, y, z, entity);
        server.BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
        return true;
    }

    // Iron ingots repair an iron golem, shears take the pumpkin of a snow golem; wax, axe and empty hand on a copper golem.
    private bool InteractGolem(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        var state = mob.State;
        if (mob.Kind == MobKind.IronGolem && name == "minecraft:iron_ingot" && mob.Health < mob.MaxHealth)
        {
            mob.Health = Math.Min(mob.MaxHealth, mob.Health + 25);
            server.PlaySound("mob.irongolem.repair", mob.X, mob.Y, mob.Z, mob.World);
            Use();
        }
        else if (mob.Kind == MobKind.SnowGolem && DropRules.IsTool(name, "shears") && !mob.Sheared)
        {
            mob.Sheared = true;
            if (ItemStack.Of("carved_pumpkin") is { } pumpkin)
                server.DropItem(pumpkin, (float)mob.X, (float)mob.Y + 1.5f, (float)mob.Z, world: mob.World);
            player.WearHeld(1);
        }
        else if (mob.Kind != MobKind.CopperGolem)
            return false;
        else if (name is null && mob.Carried is { } held)
        {
            mob.Carried = null;
            server.DropItem(held, (float)mob.X, (float)mob.Y + 0.5f, (float)mob.Z, world: mob.World);
            Broadcast(mob, InventoryPackets.MobEquipment(mob.EntityId, null, 0, 0));
        }
        else if (name == "minecraft:honeycomb" && !state.Waxed)
        {
            state.Waxed = true;
            server.PlaySound("copper.wax.on", mob.X, mob.Y, mob.Z, mob.World);
            Use();
        }
        else if (DropRules.IsTool(name, "axe") && (state.Waxed || state.Oxidation > 0))
        {
            server.PlaySound(state.Waxed ? "copper.wax.off" : "scrape", mob.X, mob.Y, mob.Z, mob.World);
            if (!state.Waxed)
                state.Oxidation--;
            state.Waxed = false;
            state.OxidizeTicks = 0;
            player.WearHeld(1);
        }
        else
            return false;
        Broadcast(mob, mob.DataPacket());
        return true;

        void Use()
        {
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
        }
    }
}
