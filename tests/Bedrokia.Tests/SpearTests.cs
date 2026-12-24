using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class SpearTests
{
    private const int Floor = 100;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena(string spear = "iron_spear", string? enchantment = null, int level = 0)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0, Pvp = true },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 32; z++)
        for (var y = Floor - 1; y < Floor + 6; y++)
            server.World.SetBlock(x, y, z, y < Floor ? Blocks.ByName("stone")! : Blocks.Air);
        var player = Join(server, 100, 2);
        var stack = ItemStack.Of(spear)!;
        player.Inventory.Main[0] = enchantment is null ? stack : Enchanting.With(stack, [(Enchanting.ByName(enchantment)!.Id, level)]);
        return (server, player);
    }

    private static BedrockConnection Join(BedrokiaServer server, long id, float z)
    {
        var player = new BedrockConnection(server, new FakeTransport(), id) { Position = (8.5f, Floor + BedrockConnection.EyeHeight, z), IsInGame = true };
        server.AddPlayer(player);
        return player;
    }

    // Moves the player forward (south, where yaw 0 looks) for some ticks, a zombie or player staying where it is.
    private static void Run(BedrokiaServer server, BedrockConnection player, int ticks, float step)
    {
        for (var t = 0; t < ticks; t++)
        {
            server.CurrentTick++;
            player.Position = (player.Position.X, player.Position.Y, player.Position.Z + step);
            foreach (var p in server.Players)
                p.TickHealth();
        }
    }

    [Fact]
    public void A_charge_hits_with_the_speed_and_wears_the_spear()
    {
        var (server, player) = Arena();
        var victim = Join(server, 101, 12);
        victim.SetFood(10, 0); // no regeneration
        player.UseItemInAir();
        Run(server, player, 20, 0.3f); // 6 blocks/s: 0.95 x 6 = 5.7
        Assert.Equal(20 - 5.7f, victim.Health, 0.05);
        Assert.Equal(1, Durability.Damage(player.Inventory.Main[0]!));
    }

    [Theory]
    [InlineData(0.2f, false, false)] // 4 blocks/s: too slow
    [InlineData(0.3f, true, false)] // button released
    [InlineData(0.3f, false, true)] // another slot
    public void No_charge_hit_when_slow_released_or_put_away(float step, bool release, bool otherSlot)
    {
        var (server, player) = Arena();
        var victim = Join(server, 101, 2 + step * 20 + 3);
        player.UseItemInAir();
        if (release)
            player.OnReleaseItem();
        if (otherSlot)
            player.Inventory.SelectedSlot = 1;
        Run(server, player, 20, step);
        Assert.Equal(20, victim.Health);
    }

    [Fact]
    public void A_wall_stops_the_spear_and_mobs_are_hit_too()
    {
        var (server, player) = Arena();
        var pig = server.Mobs.Spawn(MobKind.Pig, 8.5, Floor + 0.9, 12, server.World)!;
        for (var y = Floor; y < Floor + 3; y++)
            server.World.SetBlock(8, y, 11, Blocks.ByName("stone")!);
        player.UseItemInAir();
        Run(server, player, 20, 0.3f);
        Assert.Equal(pig.MaxHealth, pig.Health);
        for (var y = Floor; y < Floor + 3; y++)
            server.World.SetBlock(8, y, 11, Blocks.Air);
        Run(server, player, 1, 0.3f);
        Assert.True(pig.Health < pig.MaxHealth);
    }

    [Fact]
    public void One_long_move_is_not_a_speed()
    {
        Assert.Equal(0, BedrockConnection.Speed([0, 0, 4.9f, 0, 0]));
        Assert.Equal(6, BedrockConnection.Speed([0.3f, 0.3f, 0.3f, 0.3f, 0.3f]), 0.001);
        Assert.Equal(40, BedrockConnection.Speed([4, 4, 4, 4, 4]));
        Assert.Null(BedrockConnection.SegmentEntry(Vector3.Zero, Vector3.UnitZ, 2, 4, new(-1, -1, 4.5f), new(1, 1, 6)));
        Assert.Equal(3, BedrockConnection.SegmentEntry(Vector3.Zero, Vector3.UnitZ, 2, 4, new(-1, -1, 3), new(1, 1, 6)));
    }

    [Fact]
    public void Lunge_costs_food_and_wear_once_per_cooldown()
    {
        var (server, player) = Arena("iron_spear", "lunge", 2);
        var victim = Join(server, 101, 4);
        server.CurrentTick = 100;
        player.SetFood(20, 0);
        player.AttackEntity(victim.EntityId);
        player.AttackEntity(victim.EntityId);
        Assert.Equal(18, player.Food); // 4 exhaustion a level
        Assert.Equal(16, victim.Health); // iron jab: 4
        player.SetFood(6, 0);
        server.CurrentTick += 19;
        player.AttackEntity(victim.EntityId);
        Assert.Equal(6, player.Food); // too hungry
    }

    [Fact]
    public void Hidden_armour_shows_for_five_seconds_after_a_hit()
    {
        var (server, player) = Arena();
        server.CurrentTick = 200;
        Assert.False(player.ArmourHidden);
        var request = new BedrockReader(new BedrockWriter().Bool(true).ToArray());
        player.HandleInGamePacket(364, ref request);
        Assert.True(player.ArmourHidden);
        Assert.True(player.Snapshot().HideArmour);
        player.Damage(1, 0, 0);
        Assert.False(player.ArmourHidden);
        server.CurrentTick += 100;
        Assert.True(player.ArmourHidden);
        server.Config.HideArmourButton = false; // hide-armor-button=off: a choice made before does not count
        Assert.False(player.ArmourHidden);
    }

    [Fact]
    public void The_hide_armour_flag_is_bit_4_of_metadata_key_139()
    {
        static string Hex(bool hidden) => Convert.ToHexString(PlayerPackets.SetPlayerData(1, "A", hideArmour: hidden));
        var key = Convert.ToHexString(new BedrockWriter().VarUInt32(139).VarUInt32(7).Byte(7).ToArray());
        Assert.Contains(key + "20", Hex(true)); // 16, zigzag
        Assert.Contains(key + "00", Hex(false));
    }
}
