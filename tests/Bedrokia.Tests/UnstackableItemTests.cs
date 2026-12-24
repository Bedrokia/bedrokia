using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom.Items;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

[Collection("Custom registries")]
public class UnstackableItemTests
{
    static UnstackableItemTests()
    {
        CustomItemBuilder.Create("minecraft:testium_totem").WithMaxStackSize(1).WithAllowOffHand().Register();
        CustomItemBuilder.Create("minecraft:testium_pearl").WithMaxStackSize(16).Register();
    }

    private sealed class NullTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    [Theory]
    [InlineData("minecraft:totem_of_undying", 1)]
    [InlineData("minecraft:testium_totem", 1)]
    [InlineData("minecraft:testium_pearl", 16)]
    public void Dropped_items_merge_and_are_picked_up_within_their_stack_size(string id, int max)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var player = new BedrockConnection(server, new NullTransport(), 100) { Position = (100.5f, 101.62f, 100.5f), IsInGame = true };
        server.AddPlayer(player);
        for (var x = 2; x <= 6; x++)
        for (var z = 2; z <= 6; z++)
            server.World.SetBlock(x, 99, z, Blocks.ByName("stone")!);

        // Two full stacks side by side, left on the ground long enough to merge.
        for (var i = 0; i < 2; i++)
            server.DropItem(ItemStack.Of(id, max)!, 4.4f + i * 0.2f, 100, 4.5f, velocity: (0, 0, 0), pickupDelay: 0);
        for (var t = 0; t < 40; t++)
            server.TickDroppedItems(server.World);
        Assert.Equal([max, max], server.World.DroppedItems.All.Select(i => i.Stack.Count));
        Assert.All(server.World.DroppedItems.All, i => Assert.True(i.OnGround));

        player.Position = (4.5f, 101.62f, 4.5f);
        server.TickDroppedItems(server.World);

        Assert.Empty(server.World.DroppedItems.All);
        Assert.Equal([max, max], player.Inventory.Main.Slots.OfType<ItemStack>().Select(s => s.Count));
    }

    [Fact]
    public void An_old_pile_of_unstackable_items_is_split_when_it_is_added()
    {
        var inventory = new Inventory(9);
        Assert.Equal(0, inventory.Add(ItemStack.Of("minecraft:testium_totem", 3)!).Remaining);
        Assert.Equal([1, 1, 1], inventory.Slots.OfType<ItemStack>().Select(s => s.Count));
    }
}
