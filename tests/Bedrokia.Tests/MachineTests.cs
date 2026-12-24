using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Beacons, frames, campfires, crafters... (Machines.cs).</summary>
public class MachineTests
{
    private const int Floor = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.Config.SpawnProtection = 0;
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            server.World.SetBlock(x, Floor - 1, z, Blocks.GrassBlock);
            for (var y = Floor; y < Floor + 6; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, Floor + BedrockConnection.EyeHeight, 2f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static void Put(BedrokiaServer server, int x, string name)
    {
        var block = Blocks.ByName(name)!;
        server.World.SetBlock(x, Floor, 5, block);
        BedrokiaServer.MachineAt(server.World, x, Floor, 5);
    }

    private static bool Click(BedrokiaServer server, BedrockConnection player, int x, string? item, int count = 1)
    {
        player.Inventory.Main[player.Inventory.SelectedSlot] = item is null ? null : ItemStack.Of(item, count);
        return (bool)typeof(BedrockConnection).GetMethod("UseBlock", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(player, [server.World.GetBlock(x, Floor, 5)!, x, Floor, 5, 1])!;
    }

    [Fact]
    public void A_beacon_needs_its_pyramid_and_an_allowed_effect()
    {
        var (server, player) = Arena();
        Put(server, 8, "beacon");
        Assert.False(server.BeaconAllows(server.World, 8, Floor, 5, (int)EffectType.Speed, 0));
        for (var x = 7; x <= 9; x++)
        for (var z = 4; z <= 6; z++)
            server.World.SetBlock(x, Floor - 1, z, Blocks.ByName("iron_block")!);
        Assert.True(server.BeaconAllows(server.World, 8, Floor, 5, (int)EffectType.Speed, 0));
        Assert.False(server.BeaconAllows(server.World, 8, Floor, 5, (int)EffectType.Strength, 0));
        server.SetBeacon(server.World, 8, Floor, 5, (int)EffectType.Speed, 0);
        Assert.True(((System.Collections.IDictionary)typeof(BedrockConnection).GetField("_activeEffects", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(player)!).Contains(EffectType.Speed));
    }

    [Fact]
    public void A_frame_holds_one_item_and_drops_it_when_broken()
    {
        var (server, player) = Arena();
        Put(server, 8, "frame");
        Assert.True(Click(server, player, 8, "diamond", 3));
        Assert.Equal(2, player.Inventory.Held!.Count);
        Assert.Equal(1, BedrokiaServer.MachineLevel(server.World, 8, Floor, 5));
        server.SetBlockAndUpdate(8, Floor, 5, Blocks.Air);
        Assert.Contains(server.World.DroppedItems.All, d => d.Stack is { Count: 1, Type.Name: "minecraft:diamond" });
    }

    /// <summary>Java's sizes here: the client took 64 from the creative inventory, the server refused and the item vanished.</summary>
    [Theory]
    [InlineData("armor_stand")]
    [InlineData("cake")]
    [InlineData("lodestone_compass")]
    public void Items_that_stack_to_64_on_Bedrock_only(string item) => Assert.Equal(64, ItemStack.Of(item)!.MaxCount);

    [Fact]
    public void An_armor_stand_is_placed_dressed_undressed_and_broken()
    {
        var (server, player) = Arena();
        player.Inventory.Main[player.Inventory.SelectedSlot] = ItemStack.Of("armor_stand", 2);
        Assert.True((bool)typeof(BedrockConnection).GetMethod("UseItemOn", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(player, [player.Inventory.Held!, server.World.GetBlock(8, Floor - 1, 5)!, 8, Floor - 1, 5, 1])!);
        Assert.Equal(1, player.Inventory.Held!.Count);
        var stands = (List<Bedrokia.Server.Entities.ArmorStand>)typeof(Bedrokia.Server.Entities.DecorationManager).GetField("_stands", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(server.Decorations)!;
        var stand = Assert.Single(stands);
        Assert.Equal((8.5, (double)Floor, 5.5), (stand.X, stand.Y, stand.Z));
        for (var i = 0; i < 40; i++) server.Decorations.Tick(i);
        Assert.Equal(Floor, stand.Y);

        void Hold(string? item) => player.Inventory.Main[player.Inventory.SelectedSlot] = item is null ? null : ItemStack.Of(item);
        void OnStand(int action)
        {
            var reader = new Bedrokia.Protocol.BedrockReader(new Bedrokia.Protocol.BedrockWriter().VarUInt64((ulong)stand.EntityId).VarInt32(action).ToArray());
            player.OnUseItemOnEntity(ref reader);
        }
        Hold("diamond_helmet");
        OnStand(0);
        Assert.Equal("minecraft:diamond_helmet", stand.Items[0]?.Type.Name);
        Assert.Null(player.Inventory.Held);
        OnStand(0); // empty hand: undressed
        Assert.Null(stand.Items[0]);
        Assert.Contains(Enumerable.Range(0, 36), i => player.Inventory.Main[i]?.Type.Name == "minecraft:diamond_helmet");
        OnStand(1);
        Assert.Single(stands);
        OnStand(1); // a second quick hit breaks it
        Assert.Empty(stands);
        Assert.Contains(server.World.DroppedItems.All, d => d.Stack.Type.Name == "minecraft:armor_stand");
    }

    [Fact]
    public void A_campfire_cooks()
    {
        var (server, player) = Arena();
        Put(server, 8, "campfire");
        Assert.True(Click(server, player, 8, "beef"));
        var fire = server.World.GetBlockEntity(8, Floor, 5)!;
        for (var i = 0; i < 60; i++)
            server.TickCampfire(server.World, 8, Floor, 5, fire);
        Assert.Contains(server.World.DroppedItems.All, d => d.Stack.Type.Name == "minecraft:cooked_beef");
        Assert.False(fire.Data.ContainsKey("Item1"));
    }

    [Fact]
    public void A_crafter_checks_the_shape_and_skips_closed_slots()
    {
        var grid = new Inventory(9);
        foreach (var slot in new[] { 0, 1, 2, 4, 7 })
            grid[slot] = ItemStack.Of(slot < 3 ? "cobblestone" : "stick");
        Assert.Equal("minecraft:stone_pickaxe", BedrokiaServer.CraftGrid(grid)![0].Type.Name);
        (grid[7], grid[8]) = (null, ItemStack.Of("stick"));
        Assert.Null(BedrokiaServer.CraftGrid(grid));

        var (server, _) = Arena();
        Put(server, 8, "crafter");
        server.ToggleCrafterSlot(server.World, 8, Floor, 5, 0, disabled: true);
        var from = new Inventory(1) { [0] = ItemStack.Of("stick") };
        Assert.True(server.MoveOne(server.World, from, 0, from[0]!, (8, Floor + 1, 5), (8, Floor, 5), fromAbove: true));
        Assert.NotNull(server.World.GetBlockEntity(8, Floor, 5)!.Items![1]);
        Assert.Equal(2, BedrokiaServer.MachineLevel(server.World, 8, Floor, 5));
    }

    [Fact]
    public void Composter_cake_anchor_and_jukebox_answer_a_click()
    {
        var (server, player) = Arena();
        Put(server, 5, "composter");
        Assert.True(Click(server, player, 5, "wheat_seeds"));
        Assert.Equal(1, BedrokiaServer.MachineLevel(server.World, 5, Floor, 5)); // the first layer always fills
        Put(server, 6, "cake");
        Assert.True(Click(server, player, 6, "candle"));
        Assert.Equal("minecraft:candle_cake", server.World.GetBlock(6, Floor, 5)!.Name);
        Put(server, 7, "respawn_anchor");
        Assert.True(Click(server, player, 7, "glowstone"));
        Assert.Equal(3, BedrokiaServer.MachineLevel(server.World, 7, Floor, 5));
        Put(server, 8, "jukebox");
        Assert.True(Click(server, player, 8, "music_disc_cat"));
        Assert.Null(player.Inventory.Held);
        Assert.Equal(2, BedrokiaServer.MachineLevel(server.World, 8, Floor, 5));
        Assert.True(Click(server, player, 8, null));
        Assert.Contains(server.World.DroppedItems.All, d => d.Stack.Type.Name == "minecraft:music_disc_cat");
    }
}
