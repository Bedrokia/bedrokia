using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Arrows stuck in blocks, tipped arrows, the arc of potions and the aim of skeletons.</summary>
public sealed class ArrowTests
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
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        for (var y = Floor - 1; y < Floor + 6; y++)
            server.World.SetBlock(x, y, z, y < Floor ? Blocks.Stone : Blocks.Air);
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (2.5f, Floor + BedrockConnection.EyeHeight, 2.5f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static void Fly(BedrokiaServer server, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            server.Projectiles.Tick();
    }

    [Fact]
    public void The_client_gets_the_angles_of_a_projectile_not_of_a_mob()
    {
        Assert.Equal((0, 90), ProjectileManager.Angles(new Vector3(1, 0, 0)));
        Assert.Equal(45, ProjectileManager.Angles(new Vector3(0, 1, 1)).Pitch, 3);
    }

    [Fact]
    public void An_arrow_sticks_in_a_wall_is_picked_up_and_falls_with_its_block()
    {
        var (server, player) = Arena();
        server.World.SetBlock(12, Floor + 1, 8, Blocks.Stone);
        var arrow = server.Projectiles.Spawn(ProjectileManager.Arrow, server.World, new Vector3(8, Floor + 1.5f, 8.5f), new Vector3(2, 0, 0), pickup: true);
        Fly(server, 20);
        Assert.Contains(arrow, server.Projectiles.All);
        Assert.Equal((12, Floor + 1, 8), arrow.StuckIn);
        Assert.InRange(arrow.Position.X, 11.5f, 12.01f);

        server.World.SetBlock(12, Floor + 1, 8, Blocks.Air);
        Fly(server, 30);
        Assert.Equal(Floor - 1, arrow.StuckIn!.Value.Y); // on the floor now

        player.Position = (arrow.Position.X, Floor + BedrockConnection.EyeHeight, arrow.Position.Z);
        Fly(server, 12);
        Assert.Empty(server.Projectiles.All);
        Assert.Equal(1, player.Inventory.Main.Slots.Count(s => s?.Type.Name == "minecraft:arrow"));
    }

    [Fact]
    public void A_stray_slows_and_aims_and_a_potion_is_lobbed()
    {
        var (server, player) = Arena();
        var stray = server.Mobs.Spawn(MobKind.Stray, 2.5, Floor, 10.5)!;
        server.Projectiles.Shoot(stray, ProjectileManager.Arrow, new Vector3(2.5f, Floor + 1, 4.5f), new Vector3(0, 0, -1.6f), 1, 18);
        Fly(server, 5);
        Assert.InRange(player.GetEffect(EffectType.Slowness)!.DurationTicks, 1, 600);

        player.Pitch = 0;
        player.Yaw = 0;
        var potion = server.Projectiles.Launch(player, ProjectileManager.SplashPotion)!;
        Assert.Equal(0.5f, potion.Velocity.Length(), 3);
        Assert.True(potion.Velocity.Y > 0.15f);
        player.Pitch = 90;
        Assert.Equal(-0.5f, server.Projectiles.Launch(player, ProjectileManager.SplashPotion)!.Velocity.Y, 2);

        for (var t = 1; t < 40 && !stray.Aiming; t++)
            server.Mobs.Tick(t);
        Assert.True(stray.Aiming);
    }
}
