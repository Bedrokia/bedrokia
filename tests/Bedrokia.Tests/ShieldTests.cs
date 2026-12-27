using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class ShieldTests
{
    private sealed class NoTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public readonly List<byte[]> Sent = [];
        public void Send(byte[] batch) => Sent.Add(batch);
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
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "minecraft:diamond_axe")]
    public void Sneaking_with_a_shield_raises_it(bool offhand, string? weapon)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var player = new BedrockConnection(server, new NoTransport(), 100) { Position = (8.5f, 100, 8.5f), IsInGame = true };
        var foe = new BedrockConnection(server, new NoTransport(), 101) { Position = (8.5f, 100, 10.5f), IsInGame = true };
        server.AddPlayer(player);
        if (offhand)
            player.Inventory.Offhand[0] = ItemStack.Of("minecraft:shield");
        else
            player.Inventory.Main[0] = ItemStack.Of("minecraft:shield");
        if (weapon is not null)
            foe.Inventory.Main[0] = ItemStack.Of(weapon);
        long Shown() // flags from 64, key 92
        {
            var data = player.DataPacket();
            for (var flags = 0; flags < 4; flags++)
                if (data.AsSpan().IndexOf(new BedrockWriter().VarUInt32(92).VarUInt32(7).Byte(7).VarInt64((long)flags << 8).ToArray()) >= 0)
                    return flags;
            return -1;
        }
        void Hit() => player.Damage(4, foe.Position.X, foe.Position.Z, source: DamageSource.PlayerAttack(foe));

        player.TickHealth();
        Assert.Equal(0, Shown());
        Move(player, 8.5f, 8); // input flag: sneaking
        player.TickHealth();
        Assert.Equal(3, Shown()); // going up: blocking and its transition
        for (var i = 0; i < 5; i++)
            player.TickHealth();
        Assert.Equal(1, Shown());
        var health = player.Health;
        Hit();
        Assert.Equal(health, player.Health);

        player.TickHealth();
        Assert.Equal(weapon is null ? 1 : 0, Shown()); // an axe knocks it down
        if (weapon is not null)
        {
            Hit();
            Assert.True(player.Health < health);
        }
        player.Inventory.Offhand[0] = player.Inventory.Main[0] = null;
        player.TickHealth();
        Assert.Equal(0, Shown());
    }
}
