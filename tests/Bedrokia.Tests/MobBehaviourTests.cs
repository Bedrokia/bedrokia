using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Slimes, endermen, spiders, pets, drowning zombies and poisonous hits, on a stone floor in the sky.</summary>
public class MobBehaviourTests
{
    private const int Floor = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena(float z = 14f)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false,
            SpawnAnimals = false, SpawnMonsters = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.World.Time = 18000;
        for (var x = 0; x < 16; x++)
        for (var bz = 0; bz < 16; bz++)
        {
            server.World.SetBlock(x, Floor - 1, bz, Blocks.Stone);
            for (var y = Floor; y < Floor + 8; y++)
                server.World.SetBlock(x, y, bz, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, Floor + BedrockConnection.EyeHeight, z), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static void Hold(BedrockConnection player, string item) => player.Inventory.Main[player.Inventory.SelectedSlot] = ItemStack.Of(item, 64);

    [Fact]
    public void Slimes_hop_and_split_down_to_the_smallest()
    {
        var (server, player) = Arena();
        var slime = server.Mobs.Spawn(MobKind.Slime, 8.5, Floor, 5.5)!;
        MobManager.SetSize(slime, 4);
        var highest = slime.Y;
        for (var t = 1; t < 60; t++)
        {
            server.Mobs.Tick(t);
            highest = Math.Max(highest, slime.Y);
        }
        Assert.True(highest > Floor + 0.8, $"it jumps ({highest - Floor:0.00})");

        server.Mobs.Damage(slime, 100, null, player);
        var medium = server.Mobs.All.Where(m => !m.Dead).ToList();
        Assert.InRange(medium.Count, 2, 4);
        Assert.All(medium, m => Assert.Equal((2, 4f), (m.Variant, m.MaxHealth)));
        var before = server.Mobs.All.Count;
        MobManager.SetSize(medium[0], 1);
        server.Mobs.Damage(medium[0], 100, null, player);
        Assert.Equal(before, server.Mobs.All.Count); // the smallest leaves nothing
    }

    [Fact]
    public void Endermen_dodge_projectiles_and_hate_stares()
    {
        var (server, player) = Arena();
        var enderman = server.Mobs.Spawn(MobKind.Enderman, 8, Floor, 6)!;
        var at = (enderman.X, enderman.Z);
        for (var i = 0; i < 50 && at == (enderman.X, enderman.Z); i++) // the floor is one chunk: a try can miss it
            Assert.False(server.Mobs.Damage(enderman, 5, (8, 14), source: DamageSource.Projectile(player)));
        Assert.Equal(40, enderman.Health);
        Assert.NotEqual(at, (enderman.X, enderman.Z));

        (enderman.X, enderman.Y, enderman.Z) = (8, Floor, 6);
        player.Yaw = 0; // back turned
        Assert.False(MobManager.Stares(player, enderman));
        player.Yaw = 180;
        player.Pitch = (float)(-Math.Atan2(enderman.Height * 0.9 - BedrockConnection.EyeHeight, 8) * 180 / Math.PI);
        Assert.True(MobManager.Stares(player, enderman));
        server.Mobs.Tick(1);
        Assert.Same(player, enderman.AngryAt);
    }

    [Fact]
    public void Spiders_climb_walls()
    {
        var (server, player) = Arena();
        for (var x = 0; x < 16; x++)
        for (var y = Floor; y < Floor + 3; y++)
            server.World.SetBlock(x, y, 10, Blocks.Stone);
        var spider = server.Mobs.Spawn(MobKind.Spider, 8.5, Floor, 7.5)!;
        spider.AngryAt = player;
        spider.AngerTicks = 2000;
        var climbed = false;
        for (var t = 1; t < 400 && spider.Z < 11; t++)
        {
            server.Mobs.Tick(t);
            climbed |= spider.Climbing;
        }
        Assert.True(climbed);
        Assert.True(spider.Z >= 11, $"over the wall ({spider.Y - Floor:0.0}, {spider.Z:0.0})");
    }

    [Fact]
    public void Wolves_are_tamed_sit_and_come_back_from_the_save()
    {
        var (server, player) = Arena(8f);
        var wolf = server.Mobs.Spawn(MobKind.Wolf, 8.5, Floor, 6.5)!;
        for (var i = 0; i < 200 && !wolf.Tamed; i++)
        {
            Hold(player, "bone");
            Assert.True(server.Mobs.Interact(player, wolf));
        }
        Assert.True(wolf is { Tamed: true, Sitting: true, MaxHealth: 40 });
        Hold(player, "stick");
        server.Mobs.Interact(player, wolf);
        Assert.False(wolf.Sitting);
        server.Mobs.Interact(player, wolf);
        var at = (wolf.X, wolf.Z);
        for (var t = 1; t < 100; t++)
            server.Mobs.Tick(t);
        Assert.Equal(at, (wolf.X, wolf.Z)); // sitting: does not move
        server.Mobs.Damage(wolf, 1, (8, 8), player);
        Assert.Null(wolf.AngryAt); // never turns on its owner

        wolf.Sitting = true;
        var husk = server.Mobs.Spawn(MobKind.Husk, 12.5, Floor, 8.5)!;
        player.Damage(1, husk.X, husk.Z, source: DamageSource.EntityAttack(husk));
        Assert.Null(wolf.Foe); // sitting: does not fight
        wolf.Sitting = false;
        server.Mobs.Damage(husk, 1, (8, 8), player);
        Assert.Same(husk, wolf.Foe); // standing: helps its owner
        server.Mobs.Remove(husk);
        wolf.Sitting = true;
        server.Mobs.Save(server.World);
        server.Mobs.Remove(wolf);
        server.Mobs.Load(server.World);
        server.Mobs.Tick(120);
        Assert.True(Assert.Single(server.Mobs.All) is { Tamed: true, Sitting: true, MaxHealth: 40, Owner: not null });
        Assert.Same(player, server.Mobs.All[0].Master);
    }

    [Fact]
    public void Horses_buck_until_tamed()
    {
        var (server, player) = Arena(8f);
        var horse = server.Mobs.Spawn(MobKind.Horse, 8.5, Floor, 6.5)!;
        Hold(player, "stick");
        for (var t = 1; t < 20000 && !horse.Tamed; t++)
        {
            if (player.Riding is null)
            {
                (horse.X, horse.Y, horse.Z) = (8.5, Floor, 6.5);
                player.Position = (8f, Floor + BedrockConnection.EyeHeight, 8f);
                Assert.True(server.Mobs.Interact(player, horse));
            }
            server.Mobs.Tick(t);
        }
        Assert.True(horse.Tamed);
        Assert.Same(horse, player.Riding);
    }

    [Fact]
    public void Zombies_drown_into_drowned_and_husks_into_zombies()
    {
        foreach (var (from, to) in new[] { (MobKind.Zombie, MobKind.Drowned), (MobKind.Husk, MobKind.Zombie) })
        {
            var (server, _) = Arena();
            for (var x = 6; x <= 10; x++)
            for (var z = 4; z <= 8; z++)
            for (var y = Floor; y < Floor + 5; y++)
                server.World.SetBlock(x, y, z, x is 6 or 10 || z is 4 or 8 || y == Floor + 4 ? Blocks.Stone : Blocks.Water);
            var mob = server.Mobs.Spawn(from, 8.5, Floor, 6.5)!;
            mob.NameTag = "Bob";
            for (var t = 1; t <= 620; t++)
                server.Mobs.Tick(t);
            Assert.NotEqual(0, mob.Flags & (1L << 40)); // shaking
            Assert.Contains(mob, server.Mobs.All);
            for (var t = 621; t <= 920; t++)
                server.Mobs.Tick(t);
            var other = Assert.Single(server.Mobs.All);
            Assert.Equal((to, "Bob"), (other.Kind, other.NameTag));
        }
    }

    [Theory]
    [InlineData("cave_spider", EffectType.Poison, 140)]
    [InlineData("husk", EffectType.Hunger, 600)]
    public void Hits_leave_their_effect(string kind, EffectType effect, int ticks)
    {
        var (server, player) = Arena(8f);
        server.Mobs.Spawn(MobKind.ById[kind], 8, Floor, 7);
        for (var t = 1; t < 60 && player.GetEffect(effect) is null; t++)
            server.Mobs.Tick(t);
        Assert.Equal(ticks, player.GetEffect(effect)?.DurationTicks);
    }
}
