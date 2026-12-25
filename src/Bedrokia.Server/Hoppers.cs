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

using Bedrokia.Protocol;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>Brewing stands and hoppers (slots and timing as Dragonfly block/brewer.go and block/hopper.go, MIT).</summary>
public sealed partial class BedrokiaServer
{
    private const int HopperCooldown = 8;

    // One tick of a brewing stand; false when it has nothing to do until its contents change.
    private bool TickBrewing(World world, (int X, int Y, int Z) at, BlockEntity stand)
    {
        var (x, y, z) = at;
        var items = stand.Items!;
        var changed = false;
        if (stand.BurnTicks <= 0 && items[4] is { } powder)
        {
            stand.BurnTicks = stand.BurnDuration = Brewing.BrewsPerPowder;
            TakeOne(items, 4);
            changed = true;
        }
        var canBrew = Enumerable.Range(1, 3).Any(slot => Brewing.Result(items[slot], items[0]) is not null);
        if (!canBrew)
            stand.CookTicks = 0;
        else if (stand.CookTicks > 0)
        {
            if (--stand.CookTicks == 0 && (!Events.HasBrew || Events.OnBrew(new BrewEvent(new BlockPos(x, y, z), items[0]!))))
            {
                var ingredient = items[0]!;
                for (var slot = 1; slot <= 3; slot++)
                    items[slot] = Brewing.Result(items[slot], ingredient) ?? items[slot];
                TakeOne(items, 0);
                if (ingredient.Type.Name == "minecraft:dragon_breath" && ItemStack.Of("glass_bottle") is { } bottle)
                {
                    if (items[0] is null)
                        items[0] = bottle;
                    else
                        DropItem(bottle, x + 0.5f, y + 1, z + 0.5f, world: world);
                }
                PlaySound("random.potion.brewed", x + 0.5, y + 0.5, z + 0.5, world);
                changed = true;
            }
        }
        else if (stand.BurnTicks > 0)
        {
            stand.BurnTicks--;
            stand.CookTicks = Brewing.BrewTicks;
        }

        // The bottles seen on the stand.
        if (world.GetBlock(x, y, z) is { } block)
        {
            var shown = block;
            for (var slot = 1; slot <= 3; slot++)
                shown = BedrockConnection.With(shown, $"brewing_stand_slot_{"abc"[slot - 1]}_bit", (byte)(items[slot] is null ? 0 : 1));
            if (shown != block)
            {
                world.SetBlock(x, y, z, shown);
                BroadcastIn(world, Packets.UpdateBlock(x, y, z, shown.NetworkId));
            }
        }
        if (changed)
            ContainerChanged(world, x, y, z);
        world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
        var busy = stand.CookTicks > 0 || changed;
        if (!busy || changed || CurrentTick % 4 == 0)
            foreach (var viewer in _players)
                if (viewer.OpenContainerAt == at && viewer.World == world)
                    viewer.Send(BedrockConnection.ContainerData(0, stand.CookTicks), BedrockConnection.ContainerData(1, stand.BurnTicks),
                        BedrockConnection.ContainerData(2, stand.BurnDuration));
        return busy;
    }

    private static void TakeOne(Inventory items, int slot)
    {
        var stack = items[slot]!;
        stack.SetCount(stack.Count - 1);
        items[slot] = stack; // an empty stack clears the slot
    }

    private readonly List<(World World, Chunk Chunk)> _hopperChunks = [];
    private readonly List<long> _hopperScratch = [];

    /// <summary>Every hopper once in 8 ticks, one eighth of the chunks each tick so that no tick does them all.</summary>
    internal void TickHoppers()
    {
        var phase = CurrentTick % HopperCooldown;
        if (phase == 0)
        {
            _hopperChunks.Clear();
            foreach (var world in Worlds)
                foreach (var chunk in world.HopperChunks())
                    _hopperChunks.Add((world, chunk));
        }
        for (var i = (int)phase; i < _hopperChunks.Count; i += HopperCooldown)
        {
            var (world, chunk) = _hopperChunks[i];
            if (world.LoadedChunk(chunk.X, chunk.Z) != chunk)
                continue; // unloaded meanwhile
            if (world.Redstone?.Asleep(chunk.X, chunk.Z) == true)
                continue;
            _hopperScratch.Clear();
            _hopperScratch.AddRange(chunk.Hoppers);
            foreach (var packed in _hopperScratch)
            {
                var (x, y, z) = BlockPos.Unpack(packed);
                TickHopper(world, (chunk.X << 4) + x, y, (chunk.Z << 4) + z);
            }
        }
    }

    internal void TickHopper(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:hopper" } block || world.GetBlockEntity(x, y, z)?.Items is not { } items
            || Convert.ToInt32(block.States.GetValueOrDefault("toggle_bit", (byte)0)) != 0) // powered: locked
            return;
        var facing = Convert.ToInt32(block.States.GetValueOrDefault("facing_direction", 0));
        var (dx, dy, dz) = BedrockConnection.FaceOffset(facing);
        var into = Vehicles.ContainerCartAt(world, x + dx, y + dy, z + dz);
        for (var slot = 0; slot < items.Size; slot++)
            if (items[slot] is { } stack && (into is not null ? MoveWithCart(world, into, items, slot, into.Items!, (x, y, z))
                    : MoveOne(world, items, slot, stack, (x, y, z), (x + dx, y + dy, z + dz), fromAbove: facing == 0)))
                break;

        if (world.ContainerItems(x, y + 1, z) is { } above)
        {
            var kind = world.GetBlockEntity(x, y + 1, z)!;
            for (var slot = 0; slot < above.Size; slot++)
                if (above[slot] is { } stack && CanExtract(kind, slot, stack) && MoveOne(world, above, slot, stack, (x, y + 1, z), (x, y, z), fromAbove: true))
                    break;
            return;
        }
        if (PullFromMachine(world, x, y + 1, z, items))
            return;
        if (Vehicles.ContainerCartAt(world, x, y + 1, z) is { Items: { } carried } cart)
        {
            for (var slot = 0; slot < carried.Size; slot++)
                if (carried[slot] is not null && MoveWithCart(world, cart, carried, slot, items, (x, y, z)))
                    break;
            return;
        }
        if (Entities.BlockPhysics.IsSolid(world.GetBlock(x, y + 1, z)) || world.DroppedItems.InChunk(x >> 4, z >> 4) is not { Count: > 0 } dropped)
            return;
        for (var i = dropped.Count - 1; i >= 0; i--)
        {
            var item = dropped[i];
            if ((int)MathF.Floor(item.X) != x || (int)MathF.Floor(item.Z) != z || item.Y < y + 0.5f || item.Y >= y + 2)
                continue;
            var stack = item.Stack;
            if (Events.HasHopperPickup)
            {
                var ev = new HopperPickupEvent(new BlockPos(x, y, z), (ulong)item.EntityId, stack);
                if (!Events.OnHopperPickup(ev))
                    continue;
                stack = ev.Item;
            }
            if (!Swallow(world, item, stack, items))
                continue;
            ContainerChanged(world, x, y, z);
            return;
        }
    }

    private bool Swallow(World world, DroppedItem item, ItemStack stack, Inventory items)
    {
        var (changed, remaining) = items.Add(stack);
        if (changed.Count == 0)
            return false;
        world.DroppedItems.Remove(item);
        BroadcastIn(world, Packets.RemoveActor(item.EntityId));
        if (remaining > 0)
            DropItem(stack.Split(remaining), item.X, item.Y, item.Z, world: world);
        return true;
    }

    /// <summary>A hopper minecart: takes from the container above it and the items it touches.</summary>
    // ponytail: takes from containers at the pace of a hopper block; Bedrock's own pace for the cart is not documented.
    internal void TickHopperCart(Entities.Vehicle cart, long tick)
    {
        var (world, items) = (cart.World, cart.Items!);
        int x = (int)Math.Floor(cart.X), y = (int)Math.Floor(cart.Y + 0.01), z = (int)Math.Floor(cart.Z);
        if (tick % HopperCooldown == 0 && world.ContainerItems(x, y + 1, z) is { } above)
        {
            var kind = world.GetBlockEntity(x, y + 1, z)!;
            for (var slot = 0; slot < above.Size; slot++)
                if (above[slot] is { } stack && CanExtract(kind, slot, stack) && MoveWithCart(world, cart, above, slot, items, (x, y + 1, z)))
                    break;
        }
        if (world.DroppedItems.InChunk(x >> 4, z >> 4) is not { Count: > 0 } dropped)
            return;
        for (var i = dropped.Count - 1; i >= 0; i--)
        {
            var item = dropped[i];
            if (Math.Abs(item.X - cart.X) > 0.615 || Math.Abs(item.Z - cart.Z) > 0.615 || item.Y < cart.Y - 0.25 || item.Y > cart.Y + 0.95) // the two boxes touch
                continue;
            var stack = item.Stack;
            if (Events.HasMinecartPickup)
            {
                var ev = new MinecartPickupEvent((ulong)cart.EntityId, (ulong)item.EntityId, stack);
                if (!Events.OnMinecartPickup(ev))
                    continue;
                stack = ev.Item;
            }
            if (!Swallow(world, item, stack, items))
                continue;
            Vehicles.ShowItems(cart);
            return;
        }
    }

    // Moves one item between a minecart and the container block at <block>, whichever way.
    private bool MoveWithCart(World world, Entities.Vehicle cart, Inventory source, int slot, Inventory target, (int X, int Y, int Z) block)
    {
        var one = source[slot]!.Split(1);
        if (Events.HasMinecartTransfer)
        {
            var ev = new MinecartTransferEvent((ulong)cart.EntityId, new BlockPos(block.X, block.Y, block.Z), one);
            if (!Events.OnMinecartTransfer(ev))
                return false;
            one = ev.Item;
        }
        if (target.Add(one).Changed.Count == 0)
            return false;
        TakeOne(source, slot);
        ContainerChanged(world, block.X, block.Y, block.Z);
        Vehicles.ShowItems(cart);
        return true;
    }

    // What a hopper may take from below: what a furnace cooked and its empty buckets, the finished bottles of a stand.
    private static bool CanExtract(BlockEntity from, int slot, ItemStack stack) => from.Id switch
    {
        "Furnace" or "BlastFurnace" or "Smoker" => slot == 2 || slot == 1 && stack.Type.Name == "minecraft:bucket",
        "BrewingStand" => slot is >= 1 and <= 3 && from.CookTicks == 0,
        _ => true,
    };

    private static (int First, int Last) InsertSlots(BlockEntity to, ItemStack stack, bool fromAbove, int size) => to.Id switch
    {
        "Furnace" or "BlastFurnace" or "Smoker" => fromAbove ? (0, 0) : Smelting.BurnTicks(stack) > 0 ? (1, 1) : (0, -1),
        "BrewingStand" => fromAbove ? (0, 0) : stack.Type.Name == "minecraft:blaze_powder" ? (4, 4) : (1, 3),
        _ => (0, size - 1),
    };

    /// <summary>Moves one item of a container into the one at <paramref name="to"/>; false when it does not take it.</summary>
    internal bool MoveOne(World world, Inventory source, int slot, ItemStack stack, (int X, int Y, int Z) from, (int X, int Y, int Z) to, bool fromAbove)
    {
        if (world.ContainerItems(to.X, to.Y, to.Z) is not { } target)
        {
            if (!InsertInMachine(world, stack.Split(1), from, to, fromAbove))
                return false;
            TakeOne(source, slot);
            ContainerChanged(world, from.X, from.Y, from.Z);
            return true;
        }
        var entity = world.GetBlockEntity(to.X, to.Y, to.Z)!;
        var one = stack.Split(1);
        var (first, last) = InsertSlots(entity, one, fromAbove, target.Size);
        int? free = null;
        for (var i = first; i <= last; i++)
        {
            if (!BlockEntity.Accepts(entity.Id, i, one))
                continue;
            if (target[i] is { } there ? entity.Id == "BrewingStand" && i is >= 1 and <= 3 || entity.Id == "ChiseledBookshelf" || !there.StacksWith(one) || there.Count >= there.MaxCount : free is not null)
                continue;
            free = i;
            if (target[i] is not null)
                break; // filling a stack comes before an empty slot
        }
        if (entity.Id == "Crafter")
            free = CrafterSlot(entity, one);
        if (free is not { } chosen)
            return false;
        if (Events.HasItemTransfer)
        {
            var ev = new ItemTransferEvent(new BlockPos(from.X, from.Y, from.Z), new BlockPos(to.X, to.Y, to.Z), one);
            if (!Events.OnItemTransfer(ev))
                return false;
            if (ev.Item != one)
            {
                if (target[chosen] is not null)
                    return false; // a plugin changed the item: only into an empty slot
                one = ev.Item;
            }
        }
        if (target[chosen] is { } pile)
            pile.SetCount(pile.Count + 1);
        else
            target[chosen] = one;
        TakeOne(source, slot);
        ContainerChanged(world, from.X, from.Y, from.Z);
        ContainerChanged(world, to.X, to.Y, to.Z);
        return true;
    }
}
