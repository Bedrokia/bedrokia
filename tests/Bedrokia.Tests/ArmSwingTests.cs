using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class ArmSwingTests
{
    private sealed class RecordingTransport : IGameTransport
    {
        public List<byte[]> Batches { get; } = [];
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) => Batches.Add(batch);
        public void Disconnect(string reason) { }
        public int Swings(long entityId) => Batches.Count(b => b.AsSpan().IndexOf(EntityPackets.Swing(entityId)) >= 0);
    }

    // PlayerAuthInput with block actions only, on the block (8, 99, 8).
    private static void Act(BedrockConnection player, params int[] actions)
    {
        var w = new BedrockWriter().Float32(0).Float32(0).Float32(8.5f).Float32(100).Float32(8.5f)
            .Float32(0).Float32(0).Float32(0).VarUInt32(0) // move, head yaw, no flag
            .VarUInt32(1).VarUInt32(0).VarInt32(0).Bytes(new byte[8]).VarUInt64(0).Bytes(new byte[12])
            .Bool(false).Bool(false).Bool(true).VarUInt32((uint)actions.Length);
        foreach (var action in actions)
            w.VarInt32(action).VarInt32(8).VarInt32(99).VarInt32(8).VarInt32(1);
        var reader = new BedrockReader(w.ToArray());
        player.OnPlayerAuthInput(ref reader);
    }

    [Theory]
    [InlineData(GameMode.Creative)]
    [InlineData(GameMode.Survival)]
    public void The_others_see_the_arm_of_a_player_who_breaks_blocks(GameMode mode)
    {
        const int start = 0, creativeDestroy = 13, predictDestroy = 26;
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        RecordingTransport own = new(), other = new();
        var breaker = new BedrockConnection(server, own, 100) { Position = (8.5f, 100, 8.5f), IsInGame = true };
        var watcher = new BedrockConnection(server, other, 101) { Position = (10.5f, 100, 8.5f), IsInGame = true };
        server.AddPlayer(breaker);
        server.AddPlayer(watcher);
        breaker.SetGameMode(mode);
        server.World.SetBlock(8, 99, 8, Blocks.ByName("stone")!);

        if (mode == GameMode.Creative)
            Act(breaker, start, predictDestroy, creativeDestroy); // one block, one swing
        else
            Act(breaker, start);
        Assert.Equal(1, other.Swings(breaker.EntityId));

        Thread.Sleep(250);
        if (mode == GameMode.Creative)
        {
            Assert.True(server.World.GetBlock(8, 99, 8)!.IsAir);
            server.World.SetBlock(8, 99, 8, Blocks.ByName("stone")!);
            Act(breaker, creativeDestroy); // the button is still held: next block
        }
        else
            breaker.TickBreaking();
        Assert.Equal(2, other.Swings(breaker.EntityId));
        Assert.Equal(0, own.Swings(breaker.EntityId));
    }
}
