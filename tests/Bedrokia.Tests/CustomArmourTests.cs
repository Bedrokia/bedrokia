using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom.Items;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

[Collection("Custom registries")]
public class CustomArmourTests
{
    private const byte Armour = 6, Inventory = 29, Combined = 12, Cursor = 59;
    private const int Chest = 1;

    static CustomArmourTests() => CustomItemBuilder.Create("minecraft:testium_chestplate").WithMaxStackSize(1)
        .WithArmor(9).WithWearable("slot.armor.chest", 9).WithDurability(700).WithEnchantable("armor_torso", 10).Register();

    private sealed class RecordingTransport : IGameTransport
    {
        public List<byte[]> Batches { get; } = [];
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) => Batches.Add(batch);
        public void Disconnect(string reason) { }
        // Nothing is compressed or encrypted before the login: the packet is in the batch as it is.
        public bool Sent(byte[] packet) => Batches.Any(b => b.AsSpan().IndexOf(packet) >= 0);
    }

    private static (BedrokiaServer Server, BedrockConnection Player, RecordingTransport Client) Join()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var client = new RecordingTransport();
        var player = new BedrockConnection(server, client, 100) { Position = (8.5f, 100, 8.5f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player, client);
    }

    private static ItemStack Wear(BedrockConnection player)
    {
        player.Inventory.Main[0] = ItemStack.Of("minecraft:testium_chestplate")!;
        player.UseItemInAir();
        Assert.Null(player.Inventory.Main[0]);
        return player.Inventory.Armour[Chest]!;
    }

    private static void AssertClientKnows(BedrockConnection player, RecordingTransport client) =>
        Assert.True(client.Sent(InventoryPackets.InventorySlot(InventoryPackets.WindowArmour, Chest, player.Inventory.Armour[Chest]))
            || client.Sent(InventoryPackets.InventoryContent(InventoryPackets.WindowArmour, player.Inventory.Armour)));

    // One request that takes a single item from a slot to an empty one.
    private static void Move(BedrockConnection player, int request, byte from, byte fromSlot, int stackId, byte to, byte toSlot)
    {
        string? refused = null;
        player.Inventory.Rejected = reason => refused = reason;
        var body = new BedrockWriter().VarInt32(request).VarUInt32(1).VarUInt32(0).Byte(0).Byte(1)
            .Byte(from).Bool(false).Byte(fromSlot).Int32(stackId)
            .Byte(to).Bool(false).Byte(toSlot).Int32(0)
            .VarUInt32(0).Int32(0).ToArray();
        var reader = new BedrockReader(body);
        player.Inventory.HandleRequest(ref reader, GameMode.Survival, _ => { });
        Assert.Null(refused);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void A_custom_piece_is_taken_off(bool byCursor, bool damaged, bool handler)
    {
        var (server, player, client) = Join();
        var changes = 0;
        if (handler)
            server.Events.PlayerArmorChange += _ => changes++;
        var worn = Wear(player);
        AssertClientKnows(player, client);
        if (damaged)
        {
            player.Inventory.Armour[Chest] = worn = worn.WithDamage(50);
            player.SyncInventory();
            AssertClientKnows(player, client);
        }

        if (byCursor)
        {
            Move(player, -1, Armour, Chest, worn.NetworkId, Cursor, 0);
            Assert.Same(worn, player.Inventory.Ui[0]);
            Move(player, -3, Cursor, 0, -1, Inventory, 9); // the client names the stack by the request that put it there
        }
        else
            Move(player, -1, Armour, Chest, worn.NetworkId, Combined, 9);

        Assert.Null(player.Inventory.Armour[Chest]);
        Assert.Same(worn, player.Inventory.Main[9]);
        Assert.Equal(damaged ? 50 : 0, worn.Damage);
        Assert.Equal(handler ? 1 : 0, changes);
    }

    // The client ignores a new stack id on an identical worn item unless the slot was emptied first.
    [Fact]
    public void Worn_pieces_loaded_again_are_cleared_before_they_are_sent()
    {
        var (_, player, client) = Join();
        var before = Wear(player);
        player.Inventory.Offhand[0] = ItemStack.Of("minecraft:shield");
        PlayerData.Load(player.Inventory.Armour, PlayerData.Save(player.Inventory.Armour)); // as a plugin does when a player joins
        Assert.NotEqual(before.NetworkId, player.Inventory.Armour[Chest]!.NetworkId);
        client.Batches.Clear();

        player.SyncInventory();

        var sent = client.Batches.SelectMany(b => b).ToArray().AsSpan();
        foreach (var (window, items) in new[] { (InventoryPackets.WindowArmour, player.Inventory.Armour), (InventoryPackets.WindowOffhand, player.Inventory.Offhand) })
        {
            var empty = sent.IndexOf(InventoryPackets.InventoryContent(window, new Bedrokia.Server.Game.Inventory(items.Size)));
            Assert.InRange(empty, 0, sent.IndexOf(InventoryPackets.InventoryContent(window, items)) - 1);
        }
        Move(player, -1, Armour, Chest, player.Inventory.Armour[Chest]!.NetworkId, Inventory, 9);
        Assert.Null(player.Inventory.Armour[Chest]);
    }

    [Theory]
    [InlineData("hit")]
    [InlineData("mending")]
    public void A_worn_piece_the_server_changes_is_sent_and_can_be_taken_off(string change)
    {
        var (_, player, client) = Join();
        var before = Wear(player);
        if (change == "mending")
            player.Inventory.Armour[Chest] = before = Enchanting.With(before.WithDamage(50), [(Enchanting.ByName("mending")!.Id, 1)]);
        client.Batches.Clear();

        if (change == "hit")
            player.Damage(8, 0, 0);
        else
            player.AddExperience(5);

        var worn = player.Inventory.Armour[Chest]!;
        Assert.NotEqual(before.NetworkId, worn.NetworkId);
        AssertClientKnows(player, client);
        Move(player, -1, Armour, Chest, worn.NetworkId, Inventory, 9);
        Assert.Same(worn, player.Inventory.Main[9]);
    }
}
