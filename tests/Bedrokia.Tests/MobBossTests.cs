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

/// <summary>The special attacks of the warden, evoker, wither, ender dragon and shulker, tick by tick.</summary>
public class MobBossTests
{
    private const int Floor = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena(float z = 14)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var bz = 0; bz < 16; bz++)
        {
            server.World.SetBlock(x, Floor - 1, bz, Blocks.Stone);
            for (var y = Floor; y < Floor + 10; y++)
                server.World.SetBlock(x, y, bz, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, Floor + BedrockConnection.EyeHeight, z), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static bool Until(BedrokiaServer server, int ticks, Func<bool> done, Action<int>? each = null)
    {
        for (var t = 1; t <= ticks; t++)
        {
            each?.Invoke(t);
            server.Mobs.Tick(t);
            server.Projectiles.Tick();
            if (done())
                return true;
        }
        return false;
    }

    [Fact]
    public void Warden_hears_steps_then_booms_through_a_wall()
    {
        var (server, player) = Arena();
        var warden = server.Mobs.Spawn(MobKind.Warden, 8.5, Floor, 3.5)!;
        Until(server, 130, () => false);
        Assert.Empty(warden.Boss!.Anger!); // nobody moved

        // Walled in: only the sonic boom can reach the player.
        for (var x = 0; x < 16; x++)
        for (var y = Floor; y < Floor + 10; y++)
            server.World.SetBlock(x, y, 9, Blocks.Stone);
        var health = player.Health;
        Assert.True(Until(server, 600, () => player.Health < health,
            t => player.Position = (8 + t / 40 % 2, player.Position.Y, 14)));
        Assert.True(warden.Z < 9);
    }

    [Fact]
    public void Evoker_summons_three_vexes_then_bites_with_fangs()
    {
        var (server, player) = Arena(12);
        server.Mobs.Spawn(MobKind.Evoker, 8.5, Floor, 3.5);
        Assert.True(Until(server, 60, () => server.Mobs.All.Count(m => m.Kind == MobKind.Vex) == 3));
        foreach (var vex in server.Mobs.All.Where(m => m.Kind == MobKind.Vex).ToList())
            server.Mobs.Remove(vex);
        var health = player.Health;
        Assert.True(Until(server, 200, () => player.Health < health));
    }

    [Fact]
    public void Wither_charges_unharmed_then_shoots_and_deflects_arrows_below_half()
    {
        var (server, player) = Arena();
        var wither = server.Mobs.Spawn(MobKind.Wither, 8.5, Floor + 3, 3.5)!;
        Assert.False(server.Mobs.Damage(wither, 50, null));
        player.Position = (8, player.Position.Y, 40); // away from the first blast
        Assert.True(Until(server, 230, () => wither.Boss!.Charge == 0));
        Assert.Equal(600, wither.Health, 1f);

        player.Position = (8, player.Position.Y, 14);
        Assert.True(Until(server, 100, () => server.Projectiles.All.Any(p => p.Identifier == ProjectileManager.WitherSkull)));
        Assert.False(MobManager.DeflectsArrows(wither));
        player.Position = (8, player.Position.Y, 60); // out of its sight: it stays in place
        Until(server, 40, () => false);
        Assert.True(server.Mobs.Damage(wither, 400, null));
        Assert.True(MobManager.DeflectsArrows(wither));

        int x = (int)Math.Floor(wither.X), y = (int)Math.Floor(wither.Y), z = (int)Math.Floor(wither.Z);
        server.World.SetBlock(x + 1, y + 1, z, Blocks.Stone);
        Assert.True(Until(server, 25, () => server.World.GetBlock(x + 1, y + 1, z) == Blocks.Air));
    }

    [Fact]
    public void Dragon_is_healed_by_its_crystal_breathes_when_perched_and_plugins_see_its_phases()
    {
        var (server, player) = Arena();
        var dragon = server.Mobs.Spawn(MobKind.EnderDragon, 8.5, Floor, 5.5)!;
        var crystal = server.Mobs.Spawn(MobKind.EnderCrystal, 2.5, Floor + 6, 2.5)!;
        dragon.Health = 100;
        dragon.Boss = new BossState { Phase = 3 };
        var health = player.Health;
        Assert.True(Until(server, 200, () => player.Health < health)); // the breath
        Assert.True(dragon.Health > 100);

        var before = dragon.Health;
        server.Mobs.Damage(crystal, 1, null);
        Assert.True(crystal.Dead);
        Assert.True(dragon.Health <= before - 10);

        var phases = new List<int>();
        server.Events.DragonPhase += e => phases.Add(e.NewPhase);
        server.Mobs.Damage(dragon, 60, null);
        Assert.Equal([0], phases); // takes off
    }

    [Fact]
    public void Shulker_opens_and_its_bullet_follows_and_lifts_the_player()
    {
        var (server, player) = Arena(10);
        var shulker = server.Mobs.Spawn(MobKind.Shulker, 8.5, Floor, 3.5)!;
        Assert.True(MobManager.DeflectsArrows(shulker));
        Assert.True(Until(server, 100, () => server.Projectiles.All.Count > 0));
        Assert.Equal(100, shulker.Boss!.Peek);
        player.Position = (12, player.Position.Y, 10); // stepped aside
        Assert.True(Until(server, 200, () => player.GetEffect(EffectType.Levitation) is not null));
    }
}
