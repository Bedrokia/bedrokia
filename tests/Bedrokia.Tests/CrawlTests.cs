using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class CrawlTests
{
    private sealed class NoTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static void Move(BedrockConnection player, float x, params int[] flags)
    {
        var w = new BedrockWriter().Float32(0).Float32(0).Float32(x).Float32(100 + BedrockConnection.EyeHeight).Float32(8.5f)
            .Float32(0).Float32(0).Float32(0).VarUInt32((uint)flags.Length);
        foreach (var flag in flags)
            w.VarInt32(flag);
        w.VarUInt32(1).VarUInt32(0).VarInt32(0).Bytes(new byte[8]).VarUInt64(0).Bytes(new byte[12]).Bool(false).Bool(false).Bool(false);
        var reader = new BedrockReader(w.ToArray());
        player.OnPlayerAuthInput(ref reader);
    }

    [Theory]
    [InlineData(0, false, 1.8f)]
    [InlineData(32, false, 0.6f)] // gliding
    [InlineData(57, false, 0.6f)] // swimming
    [InlineData(1, true, 0.6f)] // crawling
    public void A_player_lying_down_is_shown_low(int flag, bool crawling, float height)
    {
        var expected = new BedrockWriter().VarUInt32(54).VarUInt32(3).Byte(3).Float32(height).ToArray();
        Assert.True(PlayerPackets.SetPlayerData(1, "A", actionFlags: 1L << flag, crawling: crawling).AsSpan().IndexOf(expected) >= 0);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)] // the way back is filled: it has to crawl
    public void A_refused_crawl_puts_the_player_back_where_it_stood(bool refused, bool filled, bool crawls)
    {
        const int startCrawling = 40;
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        if (refused)
            server.Events.PlayerToggleCrawl += e => e.Cancel();
        var player = new BedrockConnection(server, new NoTransport(), 100) { Position = (8.5f, 100 + BedrockConnection.EyeHeight, 8.5f), IsInGame = true };
        server.AddPlayer(player);
        var stone = Blocks.ByName("stone")!;
        for (var y = 100; y < 103; y++)
        for (var x = 7; x < 12; x++)
            server.World.SetBlock(x, y, 8, Blocks.Air);
        server.World.SetBlock(10, 101, 8, stone);

        Move(player, 9.6f);
        if (filled)
            server.World.SetBlock(9, 101, 8, stone);
        Move(player, 10.2f, startCrawling);

        Assert.Equal(crawls, player.IsCrawling);
        Assert.Equal(crawls ? 10.2f : 9.6f, player.Position.X, 3);
    }

    [Fact]
    public void Players_can_climb_ladders_and_vines()
    {
        var r = new BedrockReader(PlayerPackets.SetPlayerData(1, "A"));
        r.VarUInt32(); // packet
        r.VarUInt64(); // entity
        r.VarUInt32(); // entries
        Assert.Equal(0u, r.VarUInt32()); // key 0: the flags
        r.VarUInt32();
        r.Byte();
        Assert.NotEqual(0, r.VarInt64() & 1L << 19);
    }
}
