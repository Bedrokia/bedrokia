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

namespace Bedrokia.Server.Network;

/// <summary>Chests, trapped chests, barrels, ender chests and furnaces (window 3), ported from Dragonfly (MIT) session/world.go.</summary>
public sealed partial class BedrockConnection
{
    public const byte WindowContainer = 3;

    /// <summary>Position of the container block this player has open, or null.</summary>
    public (int X, int Y, int Z)? OpenContainerAt { get; private set; }

    private static readonly HashSet<string> ContainerBlocks =
    [
        "minecraft:chest", "minecraft:trapped_chest", "minecraft:barrel", "minecraft:ender_chest",
        "minecraft:furnace", "minecraft:lit_furnace", "minecraft:blast_furnace", "minecraft:lit_blast_furnace",
        "minecraft:smoker", "minecraft:lit_smoker", "minecraft:hopper", "minecraft:dispenser", "minecraft:dropper", "minecraft:brewing_stand", "minecraft:crafter",
    ];

    /// <summary>Opens the container at (x, y, z) if the block is one; returns false otherwise.</summary>
    internal bool TryOpenContainer(BlockType block, int x, int y, int z)
    {
        var custom = BlockEntity.FurnaceSpeed(block.Name) is not null;
        if (!custom && !ContainerBlocks.Contains(block.Name) && !block.Name.EndsWith("shulker_box") && !block.Name.EndsWith("copper_chest"))
            return false;
        var world = World;
        var entity = world.GetBlockEntity(x, y, z);
        if (entity is null && BlockEntity.For(block) is { } created) // e.g. imported worlds or older saves
        {
            world.SetBlockEntity(x, y, z, created);
            entity = created;
        }
        if (entity is null)
            return false;
        var contents = entity.Id == "EnderChest" ? Inventory.EnderChest : world.ContainerItems(x, y, z)!;
        var type = entity.Id switch { "BrewingStand" => (byte)4, "Dispenser" => (byte)6, "Dropper" => (byte)7, "Crafter" => (byte)36, "Hopper" => (byte)8, "Furnace" => (byte)2, "BlastFurnace" => (byte)27, "Smoker" => (byte)28, _ => (byte)0 };

        if (_server.Events.HasContainerOpen)
        {
            var openEv = new ContainerOpenEvent(this, WindowContainer, type, new BlockPos(x, y, z), entity.Id, contents);
            if (!_server.Events.OnContainerOpen(openEv))
            {
                CloseWindowFromServer(WindowContainer, 0);
                return true;
            }
        }

        if (custom)
        {
            OpenCustomFurnace(entity, x, y, z);
            return true;
        }
        if (OpenContainerAt is not null)
            CloseContainer(notifyClient: false); // a client that opens another without closing the first
        Inventory.OpenContainer = (contents, entity.Id);
        OpenContainerAt = world.ContainerAnchor(x, y, z);
        _screenSentAt = Environment.TickCount64;
        ShowLid((x, y, z), entity.Id, open: true);
        Send(OpenWindow(WindowContainer, type, x, y, z),
            InventoryPackets.InventoryContent(WindowContainer, contents));
        if (entity.Id is "Furnace" or "BlastFurnace" or "Smoker" or "BrewingStand")
            _server.WatchFurnace((x, y, z), World);
        return true;
    }

    // The furnace this player looks into, in its own window or a plugin's, pays the experience it holds.
    internal void TakeFurnaceExperience()
    {
        var entity = _menu?.Furnace ?? (OpenCart is null && _menu is null && OpenContainerAt is var (x, y, z) ? World.GetBlockEntity(x, y, z) : null);
        if (entity is { Id: "Furnace" or "BlastFurnace" or "Smoker" })
            _server.PayFurnaceExperience(entity, Position.X, Position.Y - EyeHeight, Position.Z, World);
    }

    /// <summary>The hopper or chest minecart, or chest boat, this player looks into, or null.</summary>
    internal Entities.Vehicle? OpenCart { get; private set; }

    internal bool CanReach(Entities.Vehicle cart) => IsInGame && !Dead && World == cart.World
        && Math.Pow(cart.X - Position.X, 2) + Math.Pow(cart.Y - Position.Y, 2) + Math.Pow(cart.Z - Position.Z, 2) < 8 * 8;

    internal void OpenCartWindow(Entities.Vehicle cart)
    {
        if (cart.Items is not { } items || cart.Gone || !CanReach(cart))
            return;
        var at = new BlockPos((int)Math.Floor(cart.X), (int)Math.Floor(cart.Y), (int)Math.Floor(cart.Z));
        if (_server.Events.HasContainerOpen
            && !_server.Events.OnContainerOpen(new ContainerOpenEvent(this, WindowContainer, cart.WindowType, at, cart.Identifier, items)))
            return;
        if (OpenContainerAt is not null)
            CloseContainer(notifyClient: false);
        Inventory.OpenContainer = (items, "Cart");
        OpenContainerAt = (at.X, at.Y, at.Z);
        OpenCart = cart;
        _screenSentAt = Environment.TickCount64;
        Send(OpenWindow(WindowContainer, cart.WindowType, at.X, at.Y, at.Z, cart.EntityId),
            InventoryPackets.InventoryContent(WindowContainer, items));
    }

    // The lid and sound of a chest, for everyone: when the first player opens it and the last one closes it.
    private void ShowLid((int X, int Y, int Z) at, string kind, bool open)
    {
        var world = World;
        var anchor = world.ContainerAnchor(at.X, at.Y, at.Z);
        if (world.GetBlock(at.X, at.Y, at.Z) is not { } block)
            return;
        var others = _server.Players.Count(p => p != this && p.OpenContainerAt == anchor && p.World == world);
        (int X, int Y, int Z)[] halves = world.GetBlockEntity(at.X, at.Y, at.Z) is { } entity && Game.World.PairOf(entity, at.Y) is { } pair ? [at, pair] : [at];
        if (block.Name == "minecraft:trapped_chest")
            foreach (var (x, y, z) in halves)
                world.Redstone?.TrappedChestViewers(x, y, z, others + (open ? 1 : 0));
        if (others > 0)
            return;
        var sound = kind switch
        {
            // Names of the vanilla resource pack (sound_definitions.json, bedrock-samples).
            "Chest" when block.Name.EndsWith("copper_chest") => "block.copper_chest" + (block.Name.Contains("oxidized") ? ".oxidized" : block.Name.Contains("weathered") ? ".weathered" : "")
                + (open ? ".open" : ".closed"),
            "Chest" => open ? "random.chestopen" : "random.chestclosed",
            "EnderChest" => open ? "random.enderchestopen" : "random.enderchestclosed",
            "ShulkerBox" => open ? "random.shulkerboxopen" : "random.shulkerboxclosed",
            "Barrel" => open ? "block.barrel.open" : "block.barrel.close",
            _ => null,
        };
        if (sound is null)
            return;
        _server.PlaySound(sound, at.X + 0.5, at.Y + 0.5, at.Z + 0.5, world, 0.5f);
        if (kind == "Barrel")
        {
            var shown = With(block, "open_bit", (byte)(open ? 1 : 0));
            world.SetBlock(at.X, at.Y, at.Z, shown);
            _server.BroadcastIn(world, Packets.UpdateBlock(at.X, at.Y, at.Z, shown.NetworkId));
            return;
        }
        foreach (var (x, y, z) in halves) // BlockEvent (gophertunnel, MIT): 1 = chest state, 1 open / 0 closed
            _server.BroadcastIn(world, new BedrockWriter().VarUInt32(BlockEventId).VarInt32(x).VarInt32(y).VarInt32(z).VarInt32(1).VarInt32(open ? 1 : 0).ToArray());
    }

    private const uint BlockEventId = 26;

    // Where the window of a custom furnace or crafting table is anchored for the client (a vanilla block only it sees).
    private (int X, int Y, int Z)? _fakeBlockAt;

    // The client opens a furnace window only on a furnace: one is shown under the player, as the menus do with chests;
    // the window works on the custom block's own furnace (OpenContainerAt), which cooks in TickFurnaces.
    private void OpenCustomFurnace(BlockEntity entity, int x, int y, int z)
    {
        CloseContainer(notifyClient: true);
        var fake = ((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y - EyeHeight) - 2, (int)Math.Floor(Position.Z));
        _fakeBlockAt = fake;
        _screenSentAt = Environment.TickCount64;
        Send(Packets.UpdateBlock(fake.Item1, fake.Item2, fake.Item3, Blocks.ByName("furnace")!.NetworkId),
            BlockEntity.DataPacket(fake.Item1, fake.Item2, fake.Item3, entity));
        var world = World;
        _server.Schedule(3, () => AfterWindowClosed(() => // the client needs the furnace before it accepts the window
        {
            if (_fakeBlockAt != fake || !IsInGame || World != world || world.GetBlockEntity(x, y, z) != entity)
                return;
            Inventory.OpenContainer = (entity.Items!, entity.Id);
            OpenContainerAt = (x, y, z);
            Send(OpenWindow(WindowContainer, 2, fake.Item1, fake.Item2, fake.Item3),
                InventoryPackets.InventoryContent(WindowContainer, entity.Items!));
            _server.WatchFurnace((x, y, z), world);
        }));
    }

    // A custom crafting table: the client computes no result in its own screen for a custom table (tested with 1.26.60),
    // so it gets the vanilla crafting screen on a vanilla table only it sees, under the player; the recipes go out as
    // "crafting_table" ones and the server checks the custom table's tags (PlayerInventory Craft).
    private void OpenCustomCraftingTable(IReadOnlyList<string> craftingTags)
    {
        CloseContainer(notifyClient: true);
        var fake = ((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y - EyeHeight) - 2, (int)Math.Floor(Position.Z));
        _fakeBlockAt = fake;
        Send(Packets.UpdateBlock(fake.Item1, fake.Item2, fake.Item3, Blocks.ByName("crafting_table")!.NetworkId));
        var world = World;
        _server.Schedule(3, () => // the client needs the table before it accepts the window
        {
            if (_fakeBlockAt != fake || !IsInGame || World != world)
                return;
            Inventory.CraftingTableOpen = true;
            Inventory.CraftingTags = craftingTags;
            Send(OpenWindow(InventoryPackets.WindowCraftingTable, InventoryPackets.ContainerTypeWorkbench, fake.Item1, fake.Item2, fake.Item3));
        });
    }

    /// <summary>After an inventory request: other players looking into the same container see the change.</summary>
    private void SyncOpenContainer()
    {
        if (OpenCart is { } cart)
        {
            _server.Vehicles.ShowItems(cart, except: this);
            return;
        }
        if (_menu is { Furnace: not null } menu && Inventory.OpenContainer?.Items == menu.Inventory)
        {
            var (world, x, y, z) = menu.FurnaceAt;
            _server.ContainerChanged(world, x, y, z);
            return;
        }
        if (OpenContainerAt is not { } at || Inventory.OpenContainer is not { } open || open.Kind == "EnderChest")
            return;
        var packet = InventoryPackets.InventoryContent(WindowContainer, open.Items);
        foreach (var viewer in _server.Players.Where(p => p != this && p.OpenContainerAt == at && p.World == World))
            viewer.Send(packet);
        if (open.Kind != "Menu" && World.GetBlockEntity(at.X, at.Y, at.Z) is { } entity)
        {
            World.LoadedChunk(at.X >> 4, at.Z >> 4)!.Dirty = true;
            if (open.Kind == "Crafter")
                BedrokiaServer.EnableFilledSlots(entity);
            World.Redstone?.ContainerChanged(at.X, at.Y, at.Z);
            if (Game.World.PairOf(entity, at.Y) is { } pair && World.LoadedChunk(pair.X >> 4, pair.Z >> 4) is { } chunk)
            {
                chunk.Dirty = true;
                World.Redstone?.ContainerChanged(pair.X, pair.Y, pair.Z);
            }
        }
        if (open.Kind is "Furnace" or "BlastFurnace" or "Smoker" or "BrewingStand")
            _server.WatchFurnace(at, World);
        _server.RefreshFurnaceMenus(open.Items);
    }

    private int _closingWindow = -1;
    private long _closingTick;

    // The server closes a window: the client answers with a close of its own, which must not be answered again (it
    // rejects that: "should have sent the server initiated packet").
    private void CloseWindowFromServer(byte window, byte type)
    {
        type = _windowTypes.GetValueOrDefault(window, type);
        _closingWindow = window;
        _closingTick = _server.CurrentTick;
        Send(InventoryPackets.ContainerClose(window, type, serverInitiated: true));
    }

    // The type each window was opened with: a close carries the same one (Dragonfly openedContainerID).
    private readonly Dictionary<byte, byte> _windowTypes = [];

    private byte[] OpenWindow(byte window, byte type, int x, int y, int z, long entityId = -1)
    {
        _windowTypes[window] = type;
        return InventoryPackets.ContainerOpen(window, type, x, y, z, entityId);
    }

    private const int CloseAnswerTicks = 20;
    private long _closeAskedTick = -1; // -1: no open window waits for the client's answer to its close

    // A screen sent before the client has answered the close of the previous window is closed with it, so it waits for
    // that answer (as PocketMine's InventoryManager), one second at most.
    private void AfterWindowClosed(Action open)
    {
        if (_closeAskedTick < 0 || _server.CurrentTick - _closeAskedTick > CloseAnswerTicks)
            open();
        else
            _server.Schedule(1, () => AfterWindowClosed(open));
    }

    /// <summary>The container was broken or the window was closed.</summary>
    internal void CloseContainer(bool notifyClient)
    {
        if (OpenContainerAt is not null)
        {
            if (_server.Events.HasContainerClose)
                _server.Events.OnContainerClose(new ContainerCloseEvent(this, WindowContainer));
        }
        if (notifyClient && OpenContainerAt is not null)
        {
            CloseWindowFromServer(WindowContainer, 0);
            _closeAskedTick = _server.CurrentTick;
        }
        CloseTrade(notifyClient);
        var (closed, kind) = (OpenContainerAt, Inventory.OpenContainer?.Kind);
        OpenContainerAt = null;
        OpenCart = null;
        Inventory.OpenContainer = null;
        if (closed is { } at && kind is not (null or "Menu" or "Cart"))
            ShowLid(at, kind, open: false);
        Inventory.SmithingPos = null;
        Inventory.LoomPos = null;
        Inventory.BeaconPos = null;
        Inventory.CartographyPos = null;
        Inventory.CraftingTableOpen = false;
        Inventory.Enchanter = null;
        Inventory.AnvilOpen = false;
        Inventory.AnvilPos = null;
        Inventory.GrindstoneOpen = false;
        Inventory.GrindstonePos = null;
        Inventory.StonecutterOpen = false;
        Inventory.StonecutterPos = null;
        if (_fakeBlockAt is var (fx, fy, fz))
        {
            _fakeBlockAt = null;
            if (World.GetBlock(fx, fy, fz) is { } real)
                Send(Packets.UpdateBlock(fx, fy, fz, real.NetworkId));
        }
        CloseMenu();
    }

    /// <summary>ContainerSetData (id 51): furnace progress bars for the players looking into it.</summary>
    internal static byte[] ContainerData(int key, int value) =>
        new BedrockWriter().VarUInt32(51).Byte(WindowContainer).VarInt32(key).VarInt32(value).ToArray();
}
