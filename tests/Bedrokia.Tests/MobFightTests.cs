// ┌───────────────────────────────────────────────────────────────────┐
// │  ____  _____ ____  ____   ___  _  __ ___    _                     │
// │ | __ )| ____|  _ \|  _ \ / _ \| |/ /|_ _|  / \                    │
// │ |  _ \|  _| | | | | |_) | | | | ' /  | |  / _ \                   │
// │ | |_) | |___| |_| |  _ <| |_| | . \  | | / ___ \                  │
// │ |____/|_____|____/|_| \_\\___/|_|\_\|___/_/   \_\                 │
// │                                                                   │
// │  Bedrokia - Minecraft: Bedrock Edition server software            │
// │  Licensed under the Apache License 2.0 - see LICENSE              │
// └───────────────────────────────────────────────────────────────────┘

using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Mobs fighting mobs, breeze and creaking, on a test world: a stone floor high in the sky of chunk (0, 0).</summary>
public class MobFightTests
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
        {
            server.World.SetBlock(x, Floor - 1, z, Blocks.Stone);
            for (var y = Floor; y < Floor + 4; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100)
        {
            Position = (8f, Floor + BedrockConnection.EyeHeight, 14f),
            IsInGame = true,
        };
        server.AddPlayer(player);
        return (server, player);
    }

    private static void Run(BedrokiaServer server, int ticks, long from = 1)
    {
        for (var t = from; t < from + ticks; t++)
        {
            server.Mobs.Tick(t);
            server.Projectiles.Tick();
        }
    }

    private static void Hide(BedrockConnection player) => player.SetGameMode(GameMode.Creative); // no mob targets it

    [Fact]
    public void An_iron_golem_kills_a_zombie_and_throws_it_up()
    {
        var (server, player) = Arena();
        Hide(player);
        server.Mobs.Spawn(MobKind.IronGolem, 4.5, Floor, 5.5);
        var zombie = server.Mobs.Spawn(MobKind.Husk, 9.5, Floor, 5.5)!;
        var top = 0.0;
        for (var t = 1; t < 400 && !zombie.Dead; t++)
        {
            Run(server, 1, t);
            top = Math.Max(top, zombie.Vy);
        }
        Assert.True(zombie.Dead);
        Assert.True(top > 0.5, $"thrown at {top}");
    }

    [Theory]
    [InlineData("wolf", "sheep")]
    [InlineData("husk", "villager")]
    [InlineData("husk", "iron_golem")]
    public void Natural_enemies_attack(string hunter, string prey)
    {
        var (server, player) = Arena();
        Hide(player);
        var attacker = server.Mobs.Spawn(MobKind.ById[hunter], 5.5, Floor, 5.5)!;
        var victim = server.Mobs.Spawn(MobKind.ById[prey], 8.5, Floor, 5.5)!;
        for (var t = 1; t < 400 && victim.Health == victim.Kind.MaxHealth; t++)
        {
            if (attacker.Dead) // a golem can kill it in one blow
                attacker = server.Mobs.Spawn(MobKind.ById[hunter], 5.5, Floor, 5.5)!;
            Run(server, 1, t);
        }
        Assert.True(victim.Health < victim.Kind.MaxHealth);
    }

    [Fact]
    public void A_snow_golem_pushes_monsters_and_hurts_blazes_only()
    {
        var (server, player) = Arena();
        Hide(player);
        var golem = server.Mobs.Spawn(MobKind.SnowGolem, 4.5, Floor, 5.5)!;
        var husk = server.Mobs.Spawn(MobKind.Husk, 11.5, Floor, 5.5)!;
        for (var t = 1; t < 300 && husk.HurtTicks == 0; t++)
            Run(server, 1, t);
        Assert.True(husk.HurtTicks > 0);
        Assert.Equal(husk.Kind.MaxHealth, husk.Health);
        Assert.Same(golem, husk.Foe);
    }

    [Fact]
    public void A_wolf_defends_its_master()
    {
        var (server, player) = Arena();
        var wolf = server.Mobs.Spawn(MobKind.Wolf, 6.5, Floor, 12.5)!;
        wolf.Master = player;
        var spider = server.Mobs.Spawn(MobKind.Husk, 9.5, Floor, 12.5)!;
        player.Damage(1, spider.X, spider.Z, source: DamageSource.EntityAttack(spider));
        Assert.Same(spider, wolf.Foe);
        for (var t = 1; t < 200 && spider.Health == spider.Kind.MaxHealth; t++)
            Run(server, 1, t);
        Assert.True(spider.Health < spider.Kind.MaxHealth);
    }

    [Fact]
    public void A_breeze_leaps_shoots_and_sends_arrows_back()
    {
        var (server, _) = Arena();
        var breeze = server.Mobs.Spawn(MobKind.Breeze, 8.5, Floor, 5.5)!;
        bool leapt = false, shot = false;
        for (var t = 1; t < 400 && !(leapt && shot); t++)
        {
            Run(server, 1, t);
            leapt |= breeze.Y > Floor + 1.5;
            shot |= server.Projectiles.All.Any(p => p.Identifier == ProjectileManager.BreezeWindCharge);
        }
        Assert.True(leapt);
        Assert.True(shot);

        breeze.HurtTicks = 0;
        var health = breeze.Health;
        var arrow = server.Projectiles.Spawn(ProjectileManager.Arrow, server.World,
            new((float)breeze.X - 1, (float)breeze.Y + 1, (float)breeze.Z), new(1.5f, 0, 0));
        server.Projectiles.Tick();
        Assert.True(arrow.Velocity.X < 0);
        Assert.Contains(arrow, server.Projectiles.All);
        Assert.Equal(health, breeze.Health);
    }

    [Fact]
    public void A_creaking_freezes_when_looked_at_and_lives_by_its_heart()
    {
        var (server, player) = Arena();
        server.World.Time = 18000;
        var heart = Blocks.ByName("minecraft:creaking_heart")!;
        server.World.SetBlock(1, Floor, 1, heart);
        var creaking = server.Mobs.Spawn(MobKind.Creaking, 8.5, Floor, 4.5)!;
        Run(server, 5);
        player.Yaw = 180; // towards -z: at the creaking
        var (x, z) = (creaking.X, creaking.Z);
        Run(server, 40, 6);
        Assert.Equal((x, z), (creaking.X, creaking.Z));
        player.Yaw = 0;
        Run(server, 20, 46);
        Assert.True(creaking.Z > z + 0.5);

        Assert.False(server.Mobs.Damage(creaking, 50, (0, 0), player));
        server.World.SetBlock(1, Floor, 1, Blocks.Air);
        Run(server, 1, 66);
        Assert.DoesNotContain(creaking, server.Mobs.All);

        server.World.SetBlock(1, Floor, 1, heart);
        var second = server.Mobs.Spawn(MobKind.Creaking, 8.5, Floor, 4.5)!;
        Run(server, 1, 67);
        Assert.Contains(second, server.Mobs.All);
        server.World.Time = 6000;
        Run(server, 1, 68);
        Assert.DoesNotContain(second, server.Mobs.All);
    }
}
