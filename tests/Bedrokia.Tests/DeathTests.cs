using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class DeathTests
{
    private const uint UpdateAbilitiesId = 187;

    private sealed class Client : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public readonly List<byte[]> Sent = [];
        public void Send(byte[] batch) => Sent.Add(batch);
        public void Disconnect(string reason) { }
        public int LastIndex(byte[] packet) => Sent.FindLastIndex(b => b.AsSpan().IndexOf(packet) >= 0);
    }

    private static (BedrokiaServer Server, BedrockConnection Player, Client Client) Join()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var (x, y, z) = server.World.Spawn;
        server.World.GetChunkAsync(x >> 4, z >> 4).Wait();
        var client = new Client();
        var player = new BedrockConnection(server, client, 100) { Position = (x + 40.5f, 200, z + 0.5f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player, client);
    }

    private static byte[] Move(float x, float y, float z, params int[] flags)
    {
        var w = new BedrockWriter().VarUInt32(PacketId.PlayerAuthInput).Float32(0).Float32(0).Float32(x).Float32(y).Float32(z)
            .Float32(0).Float32(0).Float32(0).VarUInt32((uint)flags.Length);
        foreach (var flag in flags)
            w.VarInt32(flag);
        return w.VarUInt32(1).VarUInt32(0).VarInt32(0).Bytes(new byte[8]).VarUInt64(0).Bytes(new byte[12]).Bool(false).Bool(false).Bool(false).ToArray();
    }

    private static void Handle(BedrockConnection player, byte[] packet) => player.HandlePacket(packet, packet.Length);

    private static void Respawn(BedrockConnection player) =>
        Handle(player, new BedrockWriter().VarUInt32(PacketId.Respawn).Vec3(0, 0, 0).Byte(2).VarUInt64((ulong)player.EntityId).ToArray());

    [Fact]
    public void A_respawned_player_collides_again_and_stays_at_the_spawn()
    {
        var (server, player, client) = Join();
        var died = player.Position;
        Handle(player, Move(died.X, died.Y, died.Z, 8, 25)); // sneaking, sprinting
        Assert.True(player.Sneaking);
        player.Damage(1000, 0, 0, armour: false);
        Assert.True(player.Dead);
        Assert.False(player.Sneaking);
        client.Sent.Clear();
        Respawn(player);

        Assert.False(player.Dead);
        var at = player.Position;
        var (x, _, z) = server.World.Spawn;
        Assert.Equal((x + 0.5f, z + 0.5f), (at.X, at.Z));
        var teleported = client.LastIndex(Packets.MovePlayer(100, at.X, at.Y, at.Z, 0, 0, 0, teleport: true, onGround: false));
        Assert.True(teleported >= 0);
        Assert.True(client.LastIndex(player.DataPacket()) > teleported);
        Assert.True(client.LastIndex(new BedrockWriter().VarUInt32(UpdateAbilitiesId).Int64(100).ToArray()) > teleported);

        Handle(player, Move(died.X, died.Y, died.Z)); // sent before the client knew
        Assert.Equal(at, player.Position);
        Handle(player, Move(at.X + 0.2f, at.Y, at.Z));
        Assert.Equal(at.X + 0.2f, player.Position.X);
        Handle(player, Move(at.X + 20, at.Y, at.Z)); // arrived: a jump after lost packets counts
        Assert.Equal(at.X + 20, player.Position.X);
    }

    [Fact]
    public void The_dead_do_nothing()
    {
        var (server, player, _) = Join();
        player.Inventory.Main[0] = ItemStack.Of("minecraft:diamond");
        var deaths = 0;
        server.Events.PlayerDeath += _ => deaths++;
        var nested = false;
        server.Events.PlayerDamage += _ =>
        {
            if (nested)
                return;
            nested = true;
            player.Damage(1000, 0, 0, armour: false); // a plugin that kills during the hit
        };
        player.Damage(1000, 0, 0, armour: false);
        Assert.Equal(1, deaths);
        Assert.Single(server.World.DroppedItems.All);

        var seen = 0;
        server.Events.DataPacketReceive += _ => seen++;
        var died = player.Position;
        Handle(player, Move(died.X + 1, died.Y, died.Z));
        Handle(player, new BedrockWriter().VarUInt32(PacketId.CommandRequest).String("/help").ToArray());
        Handle(player, new BedrockWriter().VarUInt32(PacketId.InventoryTransaction).ToArray());
        Handle(player, new BedrockWriter().VarUInt32(PacketId.ItemStackRequest).ToArray());
        Assert.Equal(0, seen);
        Assert.Equal(died, player.Position);
    }

    [Fact]
    public void The_dead_come_back_out_of_the_blocks_even_after_leaving()
    {
        var (server, player, _) = Join();
        var (x, y, z) = server.World.Spawn;
        for (var dy = 0; dy < 4; dy++)
            server.World.SetBlock(x, y + dy, z, Blocks.ByName("stone")!);
        player.Damage(1000, 0, 0, armour: false);
        var saved = player.Snapshot();
        Assert.Equal((x + 0.5f, z + 0.5f), (saved.X, saved.Z));
        Assert.True(saved.Y >= y + 4);
        Respawn(player);
        Assert.Equal(saved.Y + BedrockConnection.EyeHeight, player.Position.Y, 0.001f);
    }
}
