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

/// <summary>Furnaces cooking and containers closing for their viewers (vanilla furnace rules, Dragonfly block/smelter.go).</summary>
public sealed partial class BedrokiaServer
{
    // Furnaces that may be cooking; one stays here until it has nothing left to do.
    private readonly HashSet<(World World, long Pos)> _activeFurnaces = [];
    private readonly List<(World World, long Pos)> _furnaceScratch = [];

    internal void WatchFurnace((int X, int Y, int Z) at, World world) => _activeFurnaces.Add((world, BlockPos.Pack(at.X, at.Y, at.Z)));
    internal void WatchFurnace(int x, int y, int z, World world) => _activeFurnaces.Add((world, BlockPos.Pack(x, y, z)));

    /// <summary>Closes the container at <paramref name="at"/> for everyone looking into it (it was broken).</summary>
    internal void CloseContainerFor((int X, int Y, int Z) at, World world)
    {
        var broken = at;
        at = world.ContainerAnchor(at.X, at.Y, at.Z);
        for (var i = 0; i < _players.Count; i++)
        {
            var player = _players[i];
            if (player.OpenContainerAt == at && player.World == world)
                player.CloseContainer(notifyClient: true);
            else if (player.OpenMenu is { Furnace: not null } menu && menu.FurnaceAt == (world, broken.X, broken.Y, broken.Z))
                player.CloseContainer(notifyClient: true);
        }
        _activeFurnaces.Remove((world, BlockPos.Pack(broken.X, broken.Y, broken.Z)));
    }

    /// <summary>
    /// The server or a plugin changed what the container at (x, y, z) holds (hopper, dispenser, brewing...): saved, shown to those
    /// looking into it, cooked or brewed, and read again by comparators.
    /// </summary>
    public void ContainerChanged(World world, int x, int y, int z)
    {
        if (world.GetBlockEntity(x, y, z) is not { } entity)
            return;
        world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
        if (entity.Id == "ChiseledBookshelf")
            ShowBooks(world, x, y, z, entity);
        if (entity.Id == "Shelf")
            BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
        world.Redstone?.ContainerChanged(x, y, z);
        if (World.PairOf(entity, y) is { } pair && world.LoadedChunk(pair.X >> 4, pair.Z >> 4) is { } otherChunk)
        {
            otherChunk.Dirty = true;
            world.Redstone?.ContainerChanged(pair.X, pair.Y, pair.Z);
        }
        if (entity.Id is "Furnace" or "BlastFurnace" or "Smoker" or "BrewingStand")
            WatchFurnace(x, y, z, world);
        PlaylistChanged(world, x, y, z);
        var at = world.ContainerAnchor(x, y, z);
        byte[]? packet = null;
        for (var i = 0; i < _players.Count; i++)
            if (_players[i] is { Inventory.OpenContainer: { } open } viewer && viewer.OpenContainerAt == at && viewer.World == world)
                viewer.Send(packet ??= InventoryPackets.InventoryContent(BedrockConnection.WindowContainer, open.Items));
        RefreshFurnaceMenus(entity.Items);
    }

    /// <summary>The lid and sound of a chest, barrel or shulker box, for everyone around.</summary>
    internal void ShowLid(World world, (int X, int Y, int Z) at, bool open)
    {
        if (world.GetBlock(at.X, at.Y, at.Z) is not { } block || world.GetBlockEntity(at.X, at.Y, at.Z) is not { } entity)
            return;
        (int X, int Y, int Z)[] halves = World.PairOf(entity, at.Y) is { } pair ? [at, pair] : [at];
        var sound = entity.Id switch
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
        PlaySound(sound, at.X + 0.5, at.Y + 0.5, at.Z + 0.5, world, 0.5f);
        if (entity.Id == "Barrel")
        {
            var shown = BedrockConnection.With(block, "open_bit", (byte)(open ? 1 : 0));
            world.SetBlock(at.X, at.Y, at.Z, shown);
            BroadcastIn(world, Packets.UpdateBlock(at.X, at.Y, at.Z, shown.NetworkId));
            return;
        }
        foreach (var (x, y, z) in halves) // BlockEvent (gophertunnel, MIT): 1 = chest state, 1 open / 0 closed
            BroadcastIn(world, new BedrockWriter().VarUInt32(26u).VarInt32(x).VarInt32(y).VarInt32(z).VarInt32(1).VarInt32(open ? 1 : 0).ToArray());
    }

    /// <summary>
    /// A window of a plugin (see <see cref="InventoryMenu"/>) on the furnace at (x, y, z), or null when there is none:
    /// slots 0 to 2 are the furnace's own (input, fuel, result), shared by everyone looking into it, the next ones belong
    /// to this window (progress icons) and cannot be taken. Make one per player. It closes when the furnace is broken.
    /// </summary>
    public InventoryMenu? FurnaceMenu(World world, int x, int y, int z, string name, int slots, string layout)
    {
        var entity = world.GetBlockEntity(x, y, z);
        if (entity is null && world.GetBlock(x, y, z) is { } block && BlockEntity.For(block) is { } created) // e.g. imported worlds or older saves
            world.SetBlockEntity(x, y, z, entity = created);
        return entity is { Id: "Furnace" or "BlastFurnace" or "Smoker" } ? new InventoryMenu(name, slots, layout, entity, (world, x, y, z)) : null;
    }

    internal void RefreshFurnaceMenus(Inventory? items)
    {
        for (var i = 0; i < _players.Count; i++)
            if (_players[i].OpenMenu?.Furnace is { } furnace && furnace.Items == items)
                _players[i].RefreshMenu();
    }

    internal void TickFurnaces()
    {
        if (_activeFurnaces.Count == 0)
            return;

        _furnaceScratch.Clear();
        foreach (var key in _activeFurnaces)
            _furnaceScratch.Add(key);

        for (var i = 0; i < _furnaceScratch.Count; i++)
        {
            var key = _furnaceScratch[i];
            var (world, packedPos) = key;
            var (x, y, z) = BlockPos.Unpack(packedPos);
            var at = (x, y, z);
            if (world.GetBlockEntity(x, y, z) is { Id: "BrewingStand" } stand)
            {
                if (!TickBrewing(world, at, stand))
                    _activeFurnaces.Remove(key);
                continue;
            }
            if (world.GetBlockEntity(x, y, z) is not { Items: { } items } furnace || furnace.Id is not ("Furnace" or "BlastFurnace" or "Smoker"))
            {
                _activeFurnaces.Remove(key);
                continue;
            }
            var input = items[0];
            var fuel = items[1];
            var output = items[2];
            var result = input is null ? null : Smelting.Result(furnace.Id, input) is { } name ? ItemStack.Of(name) : null;
            var canCook = result is not null && (output is null || output.StacksWith(result) && output.Count < output.MaxCount);

            if (furnace.BurnTicks <= 0 && canCook && fuel is not null && Smelting.BurnTicks(fuel) is var burn and > 0)
            {
                if (Events.HasFurnaceBurn)
                {
                    var burnEv = new FurnaceBurnEvent(new BlockPos(x, y, z), fuel, burn);
                    if (!Events.OnFurnaceBurn(burnEv))
                        goto skipBurn;
                    burn = burnEv.BurnDuration;
                }
                if (Events.HasFuelBurn)
                {
                    var fuelEv = new FuelBurnEvent(new BlockPos(x, y, z), furnace.Id.ToLowerInvariant(), fuel, burn);
                    if (!Events.OnFuelBurn(fuelEv))
                        goto skipBurn;
                    burn = fuelEv.BurnTicks;
                }
                furnace.BurnTicks = furnace.BurnDuration = burn;
                var container = fuel.Type.Name == "minecraft:lava_bucket" ? ItemStack.Of("bucket") : null;
                fuel.SetCount(fuel.Count - 1);
                items[1] = fuel.Count > 0 ? fuel : container;
                SetLit(world, x, y, z, true);
                SendFurnaceContents(world, at, items);
            }
            skipBurn:
            if (furnace.BurnTicks > 0)
            {
                furnace.BurnTicks--;
                if (canCook && (furnace.CookTicks += CookStep(BlockEntity.FurnaceSpeed(world.GetBlock(x, y, z)?.Name) ?? 1, furnace.BurnTicks)) >= (furnace.Id == "Furnace" ? Smelting.FurnaceCookTicks : Smelting.FastCookTicks))
                {
                    furnace.CookTicks = 0;
                    if (Events.HasFurnaceSmelt)
                    {
                        var smeltEv = new FurnaceSmeltEvent(new BlockPos(x, y, z), input!, result!);
                        if (!Events.OnFurnaceSmelt(smeltEv))
                            goto skipSmelt;
                        result = smeltEv.Result;
                    }
                    if (Events.HasItemCook)
                    {
                        var cookEv = new ItemCookEvent(new BlockPos(x, y, z), furnace.Id.ToLowerInvariant(), input!, result!);
                        if (!Events.OnItemCook(cookEv))
                            goto skipSmelt;
                        result = cookEv.Output;
                    }
                    EarnFurnaceExperience(furnace, Smelting.Result(furnace.Id, input!)!);
                    input!.SetCount(input.Count - 1);
                    items[0] = input.Count > 0 ? input : null;
                    if (output is null)
                        items[2] = result;
                    else
                        output.SetCount(output.Count + (result?.Count ?? 1));
                    SendFurnaceContents(world, at, items);
                    world.Redstone?.ContainerChanged(x, y, z);
                }
                skipSmelt:
                if (!canCook)
                    furnace.CookTicks = 0;
            }
            else
            {
                furnace.CookTicks = 0;
                SetLit(world, x, y, z, false);
                if (!canCook || fuel is null)
                    _activeFurnaces.Remove(key); // idle: nothing to burn or nothing to cook
            }
            world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
            if (CurrentTick % 4 == 0)
            {
                for (var pIdx = 0; pIdx < _players.Count; pIdx++)
                {
                    var viewer = _players[pIdx];
                    if (viewer.OpenContainerAt == at && viewer.World == world)
                    {
                        viewer.Send(BedrockConnection.ContainerData(0, furnace.CookTicks), BedrockConnection.ContainerData(1, furnace.BurnTicks),
                            BedrockConnection.ContainerData(2, furnace.BurnDuration));
                    }
                }
            }
        }
    }

    private void SendFurnaceContents(World world, (int X, int Y, int Z) at, Inventory items)
    {
        var packet = InventoryPackets.InventoryContent(BedrockConnection.WindowContainer, items);
        for (var i = 0; i < _players.Count; i++)
        {
            var viewer = _players[i];
            if (viewer.OpenContainerAt == at && viewer.World == world)
                viewer.Send(packet);
        }
        RefreshFurnaceMenus(items);
    }

    // Cook ticks a tick: 1, or for a custom furnace 1 + 2 x (speed - 1) as AntaCore's FurnaceTile. A fraction is spread
    // over the ticks by the fuel left, which goes down by one each tick (1.5: 1, 2, 1, 2...).
    internal static int CookStep(float speed, int burnTicks)
    {
        var perTick = 1 + (speed - 1d) * 2;
        return (int)(Math.Floor((burnTicks + 1) * perTick) - Math.Floor(burnTicks * perTick));
    }

    // furnace <-> lit_furnace (same facing), and the same for blast furnaces and smokers; a custom furnace's ":lit".
    private void SetLit(World world, int x, int y, int z, bool lit)
    {
        if (world.GetBlock(x, y, z) is not { } block)
            return;
        if (block.States.Keys.FirstOrDefault(k => k.EndsWith(":lit")) is { } litKey)
        {
            var states = new OrderedDictionary<string, object>(block.States) { [litKey] = lit ? 1 : 0 };
            if (Convert.ToInt32(block.States[litKey]) != (lit ? 1 : 0) && Blocks.ByKey(new BlockType(0, block.Name, states).Key) is { } shown)
            {
                var kept = world.GetBlockEntity(x, y, z);
                world.SetBlock(x, y, z, shown);
                world.SetBlockEntity(x, y, z, kept);
                BroadcastIn(world, Packets.UpdateBlock(x, y, z, shown.NetworkId));
            }
            return;
        }
        if (!block.Name.StartsWith("minecraft:"))
            return;
        var name = block.Name["minecraft:".Length..];
        var target = lit ? (name.StartsWith("lit_") ? null : "lit_" + name) : (name.StartsWith("lit_") ? name[4..] : null);
        if (target is null || Blocks.ByKey(new BlockType(0, "minecraft:" + target, block.States).Key) is not { } swapped)
            return;
        var entity = world.GetBlockEntity(x, y, z);
        world.SetBlock(x, y, z, swapped);
        world.SetBlockEntity(x, y, z, entity); // same furnace, new look
        BroadcastIn(world, Packets.UpdateBlock(x, y, z, swapped.NetworkId));
    }
}
