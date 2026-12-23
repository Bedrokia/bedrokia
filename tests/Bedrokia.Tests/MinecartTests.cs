using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Hopper, chest and TNT minecarts.</summary>
public class MinecartTests
{
    private const int Y = 150;

    private static BedrokiaServer Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var cx = -1; cx <= 1; cx++)
        for (var cz = -1; cz <= 1; cz++)
            server.World.GetChunkAsync(cx, cz).GetAwaiter().GetResult();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            server.World.SetBlock(x, Y - 1, z, Blocks.Stone);
            for (var y = Y; y < Y + 5; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        return server;
    }

    private static void Put(BedrokiaServer s, int x, int y, int z, string block) => s.SetBlockAndUpdate(x, y, z, Blocks.ByName(block)!);

    private static void Container(BedrokiaServer s, int x, int y, int z, string block)
    {
        Put(s, x, y, z, block);
        s.World.SetBlockEntity(x, y, z, BlockEntity.For(Blocks.ByName(block)!)!);
    }

    private static void Ticks(BedrokiaServer s, int n)
    {
        for (var i = 0; i < n; i++)
            s.Tick();
    }

    private static Vehicle Cart(BedrokiaServer s, string item, string rail)
    {
        s.SetBlockAndUpdate(5, Y, 5, rail == "rail" ? Blocks.Get("rail", ("rail_direction", 0)) : Blocks.Get(rail, ("rail_data_bit", (byte)0), ("rail_direction", 0)));
        return s.Vehicles.Place(item, s.World, 5.5, Y, 5.5, 0)!;
    }

    private static int Count(Inventory items) => items.Slots.Sum(i => i?.Count ?? 0);

    [Fact]
    public void A_hopper_minecart_takes_from_above_and_from_the_ground_and_an_activator_rail_stops_it()
    {
        var s = Arena();
        Container(s, 5, Y + 1, 5, "chest");
        var chest = s.World.ContainerItems(5, Y + 1, 5)!;
        chest[0] = ItemStack.Of("diamond", 10);
        var cart = Cart(s, "hopper_minecart", "activator_rail");
        s.DropItem(ItemStack.Of("stick", 3)!, 5.5f, Y + 0.1f, 5.5f, (0, 0, 0));
        Ticks(s, 20);
        Assert.Contains(cart.Items!.Slots, i => i is { Count: 3, Type.Name: "minecraft:stick" });
        Assert.True(Count(chest) < 10);
        Assert.Equal(13, Count(chest) + Count(cart.Items!));

        Put(s, 6, Y, 5, "redstone_block");
        Ticks(s, 4);
        var left = Count(chest);
        Ticks(s, 20);
        Assert.Equal(left, Count(chest));
        Put(s, 6, Y, 5, "air");
        Ticks(s, 24);
        Assert.True(Count(chest) < left);
    }

    [Fact]
    public void A_hopper_drains_a_chest_minecart_which_keeps_its_items_when_saved()
    {
        var s = Arena();
        var cart = Cart(s, "chest_minecart", "rail");
        cart.Items![3] = ItemStack.Of("diamond", 10);
        s.Vehicles.Save(s.World);
        s.Vehicles.Load(s.World);
        Assert.Equal(10, s.Vehicles.All[^1].Items![3]!.Count);

        s.Vehicles.All[^1].Items!.Clear();
        s.World.SetBlock(5, Y - 1, 5, Blocks.Get("hopper", ("facing_direction", 0), ("toggle_bit", (byte)0)));
        s.World.SetBlockEntity(5, Y - 1, 5, BlockEntity.For(Blocks.ByName("hopper")!)!);
        Ticks(s, 20);
        var hopper = s.World.ContainerItems(5, Y - 1, 5)!;
        Assert.True(Count(hopper) > 0);
        Assert.Equal(10, Count(hopper) + Count(cart.Items));
    }

    [Fact]
    public void Tnt_minecarts_explode_once_lit_by_an_activator_rail_or_a_blast()
    {
        var s = Arena();
        var lit = Cart(s, "tnt_minecart", "activator_rail");
        s.Vehicles.Place("tnt_minecart", s.World, 7.5, Y, 5.5, 0);
        Ticks(s, 10);
        Assert.Equal(2, s.Vehicles.All.Count);
        Put(s, 4, Y, 5, "redstone_block");
        Ticks(s, 10);
        Assert.InRange(lit.Fuse, 60, 80);
        Assert.Equal(2, s.Vehicles.All.Count);
        Ticks(s, 85);
        Assert.Empty(s.Vehicles.All);
    }

    [Fact]
    public void A_lit_tnt_minecart_keeps_its_fuse_when_saved()
    {
        var s = Arena();
        var cart = Cart(s, "tnt_minecart", "rail");
        s.Vehicles.Light(cart, 50);
        s.Vehicles.Place("tnt_minecart", s.World, 7.5, Y, 5.5, 0);
        s.Vehicles.Save(s.World);
        s.Vehicles.Load(s.World);
        Assert.Equal([50, -1], s.Vehicles.All.Skip(2).Select(v => v.Fuse));
    }

    [Fact]
    public void A_chest_boat_keeps_its_items_when_saved_and_spills_them_when_broken()
    {
        var s = Arena();
        var boat = s.Vehicles.Place("oak_chest_boat", s.World, 5.5, Y, 5.5, 0)!;
        Assert.Equal(27, boat.Items!.Size);
        boat.Items[26] = ItemStack.Of("diamond", 10);
        var player = new BedrockConnection(s, new FakeTransport(), 100) { Position = (6.5f, Y + BedrockConnection.EyeHeight, 5.5f), IsInGame = true };
        s.AddPlayer(player);
        player.OpenCartWindow(boat);
        Assert.Same(boat, player.OpenCart);
        s.Vehicles.Save(s.World);
        s.Vehicles.Load(s.World);
        Assert.Equal(10, s.Vehicles.All[^1].Items![26]!.Count);

        for (var hit = 0; hit < 3; hit++, boat.HurtTicks = 0)
            s.Vehicles.Hit(player, boat);
        Assert.Null(player.OpenCart);
        Assert.Contains(s.World.DroppedItems.All, i => i.Stack is { Count: 10, Type.Name: "minecraft:diamond" });
        Assert.Contains(s.World.DroppedItems.All, i => i.Stack.Type.Name == "minecraft:oak_chest_boat");
    }

    [Fact]
    public void A_comparator_reads_the_minecart_on_a_detector_rail()
    {
        var s = Arena();
        var comparator = Blocks.Get("unpowered_comparator", ("minecraft:cardinal_direction", "west"), ("output_lit_bit", (byte)0), ("output_subtract_bit", (byte)0));
        s.SetBlockAndUpdate(6, Y, 5, comparator);
        s.SetBlockAndUpdate(7, Y, 5, Blocks.ByName("redstone_wire")!);
        var cart = Cart(s, "chest_minecart", "detector_rail");
        Ticks(s, 10);
        Assert.Equal(0, Wire());
        for (var slot = 0; slot < 27; slot++)
            cart.Items![slot] = ItemStack.Of("diamond", 32);
        Ticks(s, 10);
        Assert.Equal(8, Wire());
        cart.X = 12.5;
        Ticks(s, 40);
        Assert.Equal(0, Wire());

        int Wire() => Convert.ToInt32(s.World.GetBlock(7, Y, 5)!.States["redstone_signal"]);
    }

    private sealed class FakeTransport : IGameTransport
    {
        public System.Net.IPEndPoint RemoteEndPoint { get; } = new(System.Net.IPAddress.Loopback, 19132);
        public System.Security.Cryptography.ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }
}
