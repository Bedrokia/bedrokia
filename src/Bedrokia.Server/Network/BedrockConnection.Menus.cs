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

/// <summary>A click in a menu: the slot, the item in it and the item put there instead (null when taking).</summary>
public sealed record MenuClick(BedrockConnection Player, int Slot, ItemStack? ItemClicked, ItemStack? ItemClickedWith);

/// <summary>
/// A chest window that is not a block of the world (shops, menus, another player's inventory...): 27 slots for a
/// chest, 54 for a double chest. Like muqsit/InvMenu (MIT): a fake chest is shown under the player and opened.
/// </summary>
public sealed class InventoryMenu
{
    public InventoryMenu(string name, bool doubleChest = false)
    {
        Name = name;
        DoubleChest = doubleChest;
        Inventory = new Inventory(doubleChest ? 54 : 27);
    }

    /// <summary>
    /// A window of any size (up to 255 slots) drawn by the resource pack, as ModSmith does: it is opened on an invisible
    /// entity whose name is <paramref name="layout"/>, the hidden code the pack's ui/chest_screen.json looks for in the
    /// title to show its own grid (colours, slots, title). Without such a pack the client shows a plain chest window.
    /// </summary>
    public InventoryMenu(string name, int slots, string layout)
    {
        Name = name;
        Inventory = new Inventory(Math.Clamp(slots, 1, 255));
        Layout = layout;
    }

    // On a furnace (BedrokiaServer.FurnaceMenu): its slots first, the same items and not a copy, then the window's own.
    internal InventoryMenu(string name, int slots, string layout, BlockEntity furnace, (World World, int X, int Y, int Z) at)
    {
        Name = name;
        Inventory = new Inventory(furnace.Items!, new Inventory(Math.Clamp(slots - furnace.Items!.Size, 0, 252)));
        Layout = layout;
        Furnace = furnace;
        FurnaceAt = at;
    }

    /// <summary>The furnace behind the window, with its progress (CookTicks out of Smelting.FurnaceCookTicks, BurnTicks out of BurnDuration), or null.</summary>
    public BlockEntity? Furnace { get; }

    internal (World World, int X, int Y, int Z) FurnaceAt { get; }

    // A slot of a furnace changes only while that furnace is still there (not replaced or unloaded), and an icon never does.
    internal bool Allows(MenuClick click) => (Listener?.Invoke(click) ?? true)
        && (Furnace is null || click.Slot < Furnace.Items!.Size && FurnaceAt.World.GetBlockEntity(FurnaceAt.X, FurnaceAt.Y, FurnaceAt.Z) == Furnace);

    public string Name { get; set; }
    public bool DoubleChest { get; }
    public Inventory Inventory { get; }

    /// <summary>The pack's layout code of a window of any size (see the constructor), or null for a chest window.</summary>
    public string? Layout { get; }

    /// <summary>Called for every slot a player changes; return false to refuse it (the items go back).</summary>
    public Func<MenuClick, bool>? Listener { get; set; }

    /// <summary>
    /// Every item is a button that never moves. A click sent before the client heard that the last one was refused then
    /// counts too (the client believes the cursor holds the first button): quick clicks are not lost.
    /// </summary>
    public bool Buttons { get; set; }

    /// <summary>Called when the player closes the menu (or leaves).</summary>
    public Action<BedrockConnection>? OnClose { get; set; }

    /// <summary>The player can look but not take or put anything.</summary>
    public InventoryMenu ReadOnly()
    {
        Listener = _ => false;
        return this;
    }
}

public sealed partial class BedrockConnection
{
    private InventoryMenu? _menu;
    private (int X, int Y, int Z) _menuAt;

    /// <summary>The menu this player has open, or null.</summary>
    public InventoryMenu? OpenMenu => _menu;

    /// <summary>Opens <paramref name="menu"/> (closing what was open). The window opens a few ticks later.</summary>
    public void SendMenu(InventoryMenu menu)
    {
        CloseContainer(notifyClient: true);
        _screenSentAt = Environment.TickCount64;
        _menuRetries = 0;
        if (menu.Layout is { } layout)
        {
            SendLayoutMenu(menu, layout);
            return;
        }
        SendChestMenu(menu);
    }

    private int _chestMenus;

    private void SendChestMenu(InventoryMenu menu)
    {
        var sent = ++_chestMenus; // the same menu may be sent again before it opens: only the last one does
        var feet = ((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y - EyeHeight) - 2, (int)Math.Floor(Position.Z));
        _menu = menu;
        _menuAt = feet;
        var chest = Blocks.ByName("chest")!;
        var (x, y, z) = feet;
        Send(Packets.UpdateBlock(x, y, z, chest.NetworkId), MenuChestData(x, y, z, menu, pairX: menu.DoubleChest ? x + 1 : null));
        if (menu.DoubleChest)
            Send(Packets.UpdateBlock(x + 1, y, z, chest.NetworkId), MenuChestData(x + 1, y, z, menu, pairX: x));
        // The client needs the chest and its data before it accepts the window.
        _server.Schedule(3, () => AfterWindowClosed(() =>
        {
            if (_menu != menu || _chestMenus != sent || !IsInGame)
                return;
            Inventory.OpenContainer = (menu.Inventory, "Menu");
            Inventory.MenuListener = (slot, clicked, with) => MenuClicked(menu, slot, clicked, with);
            Inventory.MenuButtons = menu.Buttons;
            OpenContainerAt = feet;
            Send(OpenContainerWindow(0, x, y, z), MenuContent(menu));
        }));
    }

    private long _menuEntity = -1;
    private int _menuRetries;

    // The client refused the window because the chat was still open (a menu opened by a command). It believes a window is
    // there until the server closes it: then the menu is shown again, or lost if it is refused again and again.
    private void OnWindowRefused()
    {
        if (_menu is not { } menu || OpenContainerAt is null || ++_menuRetries > 3
            || Environment.TickCount64 - _screenSentAt > 5000)
        {
            CloseContainer(notifyClient: true);
            if (_shownWindow >= 0) // the inventory, an anvil...: the client waits for this close too
                CloseWindowFromServer((byte)_shownWindow, 0);
            return;
        }
        CloseWindowFromServer(WindowContainer, 0);
        _closeAskedTick = _server.CurrentTick;
        (OpenContainerAt, Inventory.OpenContainer, Inventory.MenuListener) = (null, null, null);
        if (menu.Layout is { } layout)
        {
            Send(Packets.RemoveActor(_menuEntity));
            SendLayoutMenu(menu, layout);
            return;
        }
        RestoreMenuBlocks(menu);
        SendChestMenu(menu);
    }

    // ModSmith's way: an invisible entity named with the layout code, holding a container of the menu's size, riding
    // the player (it stays in reach), and the window opened on it.
    private void SendLayoutMenu(InventoryMenu menu, string layout)
    {
        var feet = ((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y - EyeHeight), (int)Math.Floor(Position.Z));
        var id = _server.NextEntityId();
        _menu = menu;
        _menuAt = feet;
        _menuEntity = id;
        const long invisible = 1L << 5;
        const sbyte containerInventory = -1; // WindowTypes::INVENTORY, as ModSmith
        Send(Entities.EntityPackets.AddActor(id, Entities.ActorIdentifiers.InventoryHolder, Position.X, Position.Y - EyeHeight, Position.Z, 0, 1, 1, 0, 0, 0,
                invisible, nameTag: layout + menu.Name, showName: false), // the name after the code: the pack can show it ($container_title)
            Entities.EntityPackets.ContainerData(id, containerInventory, menu.Inventory.Size),
            Entities.VehicleManager.Link(EntityId, id, mount: true));
        _server.Schedule(2, () => AfterWindowClosed(() =>
        {
            if (_menu != menu || !IsInGame)
                return;
            Inventory.OpenContainer = (menu.Inventory, "Menu");
            Inventory.MenuListener = (slot, clicked, with) => MenuClicked(menu, slot, clicked, with);
            Inventory.MenuButtons = menu.Buttons;
            OpenContainerAt = feet;
            Send(OpenContainerWindow(0, feet.Item1, feet.Item2, feet.Item3, id),
                MenuContent(menu));
        }));
    }

    /// <summary>Closes the open window (menu, chest, furnace...), like PocketMine removeCurrentWindow.</summary>
    public void CloseWindow() => CloseContainer(notifyClient: true);

    // What the client shows in the open menu, and the slots it changed itself since (a click, even a refused one).
    private (ItemStack? Stack, int Count)[] _menuShown = [];
    private readonly HashSet<int> _menuTouched = [];

    private bool MenuClicked(InventoryMenu menu, int slot, ItemStack? clicked, ItemStack? with)
    {
        _menuTouched.Add(slot);
        return menu.Allows(new MenuClick(this, slot, clicked, with));
    }

    private byte[] MenuContent(InventoryMenu menu)
    {
        _menuShown = [.. menu.Inventory.Slots.Select(s => (s, s?.Count ?? 0))];
        _menuTouched.Clear();
        return InventoryPackets.InventoryContent(WindowContainer, menu.Inventory);
    }

    /// <summary>Sends the menu's items again after changing them while it is open: only the slots that differ, or the whole window flickers.</summary>
    public void RefreshMenu()
    {
        if (_menu is not { } menu || Inventory.OpenContainer?.Items != menu.Inventory)
            return;
        var items = menu.Inventory;
        // Others change these items or know them by their own ids: everything is sent.
        if (menu.Furnace is not null || _menuShown.Length != items.Size || _server.Players.Any(p => p != this && p.Inventory.OpenContainer?.Items == items))
        {
            Send(MenuContent(menu));
            return;
        }
        List<byte[]> changed = [];
        for (var i = 0; i < items.Size; i++)
        {
            var (old, count) = _menuShown[i];
            var now = items[i];
            var same = now is null ? old is null : old is not null && now.Count == count && now.StacksWith(old);
            if (same && now is not null && now.NetworkId != old!.NetworkId)
                items[i] = now = now.WithNetworkId(old.NetworkId); // drawn again by the plugin: the client keeps the one it has
            if (!same || _menuTouched.Contains(i))
                changed.Add(InventoryPackets.InventorySlot(WindowContainer, i, now));
            _menuShown[i] = (now, now?.Count ?? 0);
        }
        _menuTouched.Clear();
        if (changed.Count > 0)
            Send([.. changed]);
    }

    private static byte[] MenuChestData(int x, int y, int z, InventoryMenu menu, int? pairX)
    {
        var nbt = new OrderedDictionary<string, object>
        {
            ["id"] = "Chest", ["x"] = x, ["y"] = y, ["z"] = z, ["isMovable"] = (byte)0, ["CustomName"] = menu.Name,
        };
        if (pairX is { } px)
        {
            nbt["pairx"] = px;
            nbt["pairz"] = z;
            nbt["pairlead"] = (byte)(px > x ? 1 : 0);
        }
        return new BedrockWriter().VarUInt32(56).VarInt32(x).VarInt32(y).VarInt32(z).Bytes(Nbt.Write(nbt, network: true)).ToArray();
    }

    // The menu closed: the real blocks come back and the plugin is told.
    private void CloseMenu()
    {
        if (_menu is not { } menu)
            return;
        _menu = null;
        Inventory.MenuListener = null;
        if (_menuEntity >= 0)
        {
            Send(Packets.RemoveActor(_menuEntity));
            _menuEntity = -1;
            menu.OnClose?.Invoke(this);
            return;
        }
        RestoreMenuBlocks(menu);
        menu.OnClose?.Invoke(this);
    }

    private void RestoreMenuBlocks(InventoryMenu menu)
    {
        var (x, y, z) = _menuAt;
        foreach (var bx in menu.DoubleChest ? new[] { x, x + 1 } : [x])
        {
            if (World.GetBlock(bx, y, z) is { } real)
                Send(Packets.UpdateBlock(bx, y, z, real.NetworkId));
            if (World.GetBlockEntity(bx, y, z) is { Hidden: false } entity)
                Send(BlockEntity.DataPacket(bx, y, z, entity));
        }
    }
}
