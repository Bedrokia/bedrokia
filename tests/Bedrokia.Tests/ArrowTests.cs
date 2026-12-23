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
    public void Only_the_players_near_a_projectile_get_it()
    {
        var (server, player) = Arena();
        var far = new BedrockConnection(server, new FakeTransport(), 101) { Position = (500, Floor + BedrockConnection.EyeHeight, 2.5f), IsInGame = true };
        server.AddPlayer(far);
        var arrow = server.Projectiles.Spawn(ProjectileManager.Arrow, server.World, new Vector3(8, Floor + 1, 8), new Vector3(0, -1, 0));
        Assert.Same(player, Assert.Single(arrow.Viewers));

        Fly(server, 5); // stuck in the floor: who comes later sees it too, who leaves no longer
        Assert.NotNull(arrow.StuckIn);
        (far.Position, player.Position) = (player.Position, far.Position);
        Fly(server, 10);
        Assert.Same(far, Assert.Single(arrow.Viewers));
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
    public void A_trident_sticks_and_only_its_thrower_takes_it_back_as_it_was()
    {
        var (server, player) = Arena();
        var other = new BedrockConnection(server, new FakeTransport(), 101) { Position = (8.5f, Floor + BedrockConnection.EyeHeight, 8.5f), IsInGame = true };
        server.AddPlayer(other);
        player.Yaw = 0;
        player.Pitch = 60;
        var item = ItemStack.Of("trident")!.WithDamage(7).WithName("Mine");
        var trident = server.Projectiles.Fire(player, ProjectileManager.Trident, 4, 8, item, pickup: true);
        player.Position = (14.5f, Floor + BedrockConnection.EyeHeight, 14.5f);
        Fly(server, 5);
        Assert.NotNull(trident.StuckIn);
        other.Position = (trident.Position.X, Floor + BedrockConnection.EyeHeight, trident.Position.Z);
        Fly(server, 12);
        Assert.Contains(trident, server.Projectiles.All);
        player.Position = other.Position;
        Fly(server, 12);
        Assert.Empty(server.Projectiles.All);
        Assert.Empty(server.World.DroppedItems.All);
        var back = Assert.Single(player.Inventory.Main.Slots, s => s is not null)!;
        Assert.Equal(7, back.Damage);
        Assert.True(back.Nbt!.ContainsKey("display"));

        // Left there, it becomes an item instead of vanishing.
        player.Position = (2.5f, Floor + BedrockConnection.EyeHeight, 2.5f);
        server.Projectiles.Fire(player, ProjectileManager.Trident, 4, 8, back, pickup: true);
        player.Position = other.Position = (14.5f, Floor + BedrockConnection.EyeHeight, 14.5f);
        Fly(server, 1300);
        Assert.Equal(7, Assert.Single(server.World.DroppedItems.All).Stack.Damage);
    }

    [Fact]
    public void An_arrow_whose_block_goes_while_another_covers_it_stays_somewhere_and_hurts_nobody()
    {
        var (server, player) = Arena();
        server.World.SetBlock(12, Floor + 1, 8, Blocks.Stone);
        var arrow = server.Projectiles.Spawn(ProjectileManager.Arrow, server.World, new Vector3(8, Floor + 1.5f, 8.5f), new Vector3(2, 0, 0), damage: 6);
        Fly(server, 20);
        player.Position = (arrow.Position.X, Floor + BedrockConnection.EyeHeight, arrow.Position.Z);
        server.World.SetBlock((int)arrow.Position.X, Floor + 1, 8, Blocks.Stone);
        server.World.SetBlock(12, Floor + 1, 8, Blocks.Air);
        var health = player.Health;
        Fly(server, 5);
        Assert.False(float.IsNaN(arrow.Position.X));
        Assert.Equal(health, player.Health);
    }

    [Fact]
    public void A_drowned_with_a_trident_throws_it()
    {
        var (server, player) = Arena();
        server.World.Time = 18000;
        var drowned = server.Mobs.Spawn(MobKind.Drowned, 2.5, Floor, 9.5)!;
        drowned.Trident = true;
        for (var t = 1; t < 60 && server.Projectiles.All.Count == 0; t++)
            server.Mobs.Tick(t);
        var thrown = Assert.Single(server.Projectiles.All);
        Assert.Equal(ProjectileManager.Trident, thrown.Identifier);
        Assert.False(thrown.Pickup);
        Assert.True(thrown.Velocity.Z < -3);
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
