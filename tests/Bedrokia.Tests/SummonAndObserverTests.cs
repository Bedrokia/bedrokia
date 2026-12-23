using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Placing observers, building a wither, end crystals.</summary>
public class SummonAndObserverTests
{
    private const int Y = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static BedrokiaServer Arena(bool mobs = true)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, Mobs = mobs, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        for (var y = Y - 1; y < Y + 4; y++)
            server.World.SetBlock(x, y, z, y < Y ? Blocks.Stone : Blocks.Air);
        return server;
    }

    [Theory]
    [InlineData(0f, 0f, "south")]
    [InlineData(-90f, 0f, "east")]
    [InlineData(0f, 80f, "down")]
    [InlineData(0f, -80f, "up")]
    public void An_observer_watches_where_the_player_looks(float yaw, float pitch, string watches)
    {
        var placed = Assert.Single(BlockPlacement.Place(Blocks.ByName("observer")!, 0, 0, 0, 1, 0.5f, yaw, pitch, (_, _, _) => true));
        Assert.Equal(watches, placed.Block.States["minecraft:facing_direction"]);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(false, -1)]
    public void Three_skulls_on_a_soul_sand_T_become_one_wither(bool alongX, int last)
    {
        var server = Arena();
        var (dx, dz) = alongX ? (1, 0) : (0, 1);
        BuildT(server, dx, dz);
        var skull = server.World.GetBlock(8, Y + 2, 8)!;
        server.World.SetBlock(8 + dx * last, Y + 2, 8 + dz * last, Blocks.Air);
        Assert.False(server.TryBuildWither(server.World, 8, Y + 2, 8)); // a skull is missing
        server.World.SetBlock(8 + dx * last, Y + 2, 8 + dz * last, skull);
        Assert.True(server.TryBuildWither(server.World, 8 + dx * last, Y + 2, 8 + dz * last));
        Assert.Single(server.Mobs.All, m => m.Kind == MobKind.Wither);
        Assert.True(server.World.GetBlock(8, Y, 8)!.IsAir);
        Assert.True(server.World.GetBlock(8 + dx, Y + 1, 8 + dz)!.IsAir);
        Assert.True(server.World.GetBlock(8 - dx, Y + 2, 8 - dz)!.IsAir);
    }

    [Fact]
    public void Without_mobs_the_blocks_stay()
    {
        var server = Arena(mobs: false);
        BuildT(server, 1, 0);
        Assert.False(server.TryBuildWither(server.World, 8, Y + 2, 8));
        Assert.Equal("minecraft:soul_sand", server.World.GetBlock(8, Y, 8)!.Name);
    }

    [Fact]
    public void A_dispenser_places_the_last_skull_of_a_wither()
    {
        var server = Arena();
        BuildT(server, 1, 0);
        server.World.SetBlock(9, Y + 2, 8, Blocks.Air);
        var dispenser = Blocks.Get("dispenser", ("facing_direction", 4), ("triggered_bit", (byte)0));
        foreach (var (x, y) in new[] { (10, Y + 2), (4, Y) })
        {
            server.World.SetBlock(x, y, 8, dispenser);
            var entity = BlockEntity.For(dispenser)!;
            entity.Items![0] = ItemStack.Of("wither_skeleton_skull", 1);
            server.World.SetBlockEntity(x, y, 8, entity);
            server.OnRedstoneActivated(server.World, x, y, 8, dispenser);
            Assert.Null(entity.Items[0]);
        }
        Assert.Single(server.Mobs.All, m => m.Kind == MobKind.Wither);
        Assert.True(server.World.GetBlock(9, Y + 2, 8)!.IsAir);
        Assert.Equal("minecraft:wither_skeleton_skull", server.World.GetBlock(3, Y, 8)!.Name); // alone: only placed
    }

    private static void BuildT(BedrokiaServer server, int dx, int dz)
    {
        server.World.SetBlock(8, Y, 8, Blocks.ByName("soul_sand")!);
        for (var i = -1; i <= 1; i++)
        {
            server.World.SetBlock(8 + dx * i, Y + 1, 8 + dz * i, Blocks.ByName(i == 0 ? "soul_soil" : "soul_sand")!);
            server.World.SetBlock(8 + dx * i, Y + 2, 8 + dz * i, Blocks.ByName("wither_skeleton_skull")!);
        }
    }

    [Fact]
    public void An_end_crystal_stands_on_obsidian_once()
    {
        var server = Arena();
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, Y + BedrockConnection.EyeHeight, 2f), IsInGame = true };
        server.AddPlayer(player);
        Assert.Equal("minecraft:wither_skeleton_skull", BedrockConnection.PlacedBlock(ItemStack.Of("wither_skeleton_skull"))?.Name);
        server.World.SetBlock(5, Y, 5, Blocks.ByName("obsidian")!);
        Assert.False(Use(5, Y - 1, 7)); // stone
        Assert.True(Use(5, Y, 5));
        Assert.False(Use(5, Y, 5)); // one is there already
        Assert.Single(server.Mobs.All, m => m.Kind == MobKind.EnderCrystal);

        bool Use(int x, int y, int z) => (bool)typeof(BedrockConnection).GetMethod("UseSpecialItemOn", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(player, ["end_crystal", server.World.GetBlock(x, y, z)!, x, y, z, 1])!;
    }
}
