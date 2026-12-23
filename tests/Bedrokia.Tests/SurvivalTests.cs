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

/// <summary>What the surroundings do to a player, and the food, effects and enchantments of survival.</summary>
public partial class SurvivalTests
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
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            server.World.SetBlock(x, Floor - 1, z, Blocks.ByName("stone")!);
            for (var y = Floor; y < Floor + 8; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        return (server, Join(server, 100, 8.5f, 8.5f));
    }

    private static BedrockConnection Join(BedrokiaServer server, long id, float x, float z)
    {
        var player = new BedrockConnection(server, new FakeTransport(), id) { Position = (x, Floor + BedrockConnection.EyeHeight, z), IsInGame = true };
        server.AddPlayer(player);
        player.SetFood(10, 0); // no natural regeneration
        return player;
    }

    private static float Lost(BedrockConnection player, int ticks)
    {
        var before = player.Health;
        for (var i = 0; i < ticks; i++)
            player.TickHealth();
        return before - player.Health;
    }

    private static void Put(BedrokiaServer server, string block, int dy = 0, params (string, object)[] states) =>
        server.World.SetBlock(8, Floor + dy, 8, states.Length == 0 ? Blocks.ByName(block)! : Blocks.Get(block, states));

    [Theory]
    [InlineData("minecraft:cactus", 0, 2)]
    [InlineData("minecraft:campfire", 0, 2)]
    [InlineData("minecraft:soul_campfire", 0, 4)]
    [InlineData("minecraft:magma", -1, 2)]
    [InlineData("minecraft:soul_fire", 0, 4)]
    [InlineData("minecraft:fire", 0, 2)]
    [InlineData("minecraft:lava", 0, 8)]
    [InlineData("minecraft:poppy", 0, 0)]
    public void Blocks_that_hurt(string block, int dy, float inOneSecond)
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor + dy, 8, Blocks.ByName(block)!);
        Assert.Equal(inOneSecond, Lost(player, 20));
        Assert.Equal(block.EndsWith("fire") && !block.EndsWith("campfire") || block.EndsWith("lava"), player.FireTicks > 0);
    }

    [Fact]
    public void A_burning_player_keeps_burning_until_it_is_in_water()
    {
        var (server, player) = Arena();
        Put(server, "fire");
        player.TickHealth();
        Lost(player, 10);
        Put(server, "air");
        Assert.InRange(Lost(player, 60), 2, 4);
        Assert.True(player.FireTicks > 0);
        server.World.SetBlock(8, Floor, 8, Fluids.Source("water"));
        Lost(player, 10);
        Assert.Equal(0, player.FireTicks);
    }

    [Fact]
    public void Fire_resistance_creative_god_and_a_refusing_plugin_stop_lava()
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("lava")!);
        player.God = true;
        Assert.Equal(0, Lost(player, 40));
        Assert.Equal(0, player.FireTicks);
        player.God = false;
        player.AddEffect(new EffectInstance(EffectType.FireResistance, 0, 1000));
        Assert.Equal(0, Lost(player, 40));
        player.RemoveEffect(EffectType.FireResistance);
        var causes = new HashSet<DamageCause>();
        void Refuse(PlayerDamageEvent e) { causes.Add(e.Source.Cause); e.Cancel(); }
        server.Events.PlayerDamage += Refuse;
        Assert.Equal(0, Lost(player, 40));
        Assert.Equal([DamageCause.Lava], causes);
    }

    [Fact]
    public void Fire_protection_and_sneaking_or_frost_walker_help()
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("lava")!);
        player.Inventory.Armour[1] = Enchanting.With(ItemStack.Of("elytra")!, [(1, 4)]); // no armour points, 8 of protection
        Assert.Equal(8 * (1 - 8 * 0.04f), Lost(player, 20), 3);

        (server, player) = Arena();
        server.World.SetBlock(8, Floor - 1, 8, Blocks.ByName("magma")!);
        player.Inventory.Armour[3] = Enchanting.With(ItemStack.Of("leather_boots")!, [(25, 1)]);
        Assert.Equal(0, Lost(player, 40));
    }

    [Fact]
    public void A_hazard_does_not_protect_from_the_next_hit()
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("campfire")!);
        Assert.Equal(1, Lost(player, 10));
        player.Damage(3, 0, 0, armour: false);
        Assert.Equal(16, player.Health);
    }

    [Fact]
    public void Drowning_after_15_seconds_unless_something_helps()
    {
        var (server, player) = Arena();
        for (var y = 0; y < 3; y++)
            server.World.SetBlock(8, Floor + y, 8, Fluids.Source("water"));
        Assert.Equal(0, Lost(player, 300));
        Assert.Equal(0, player.AirSupply);
        Assert.Equal(2, Lost(player, 20));
        Assert.Equal(2, Lost(player, 20));
        player.AddEffect(new EffectInstance(EffectType.ConduitPower, 0, 1000));
        Assert.Equal(0, Lost(player, 100));
        Assert.Equal(300, player.AirSupply);

        // Eyes out of the water: no air is lost.
        player.RemoveEffect(EffectType.ConduitPower);
        server.World.SetBlock(8, Floor + 1, 8, Blocks.Air);
        Lost(player, 50);
        Assert.Equal(300, player.AirSupply);
    }

    [Fact]
    public void Respiration_makes_air_last_longer()
    {
        var (server, player) = Arena();
        for (var y = 0; y < 3; y++)
            server.World.SetBlock(8, Floor + y, 8, Fluids.Source("water"));
        player.Inventory.Armour[0] = Enchanting.With(ItemStack.Of("leather_helmet")!, [(6, 3)]);
        Lost(player, 300);
        Assert.InRange(player.AirSupply, 180, 270); // a quarter of the ticks
    }

    [Fact]
    public void Buried_players_suffocate_but_never_in_partial_blocks()
    {
        var (server, player) = Arena();
        string[] harmless = ["oak_stairs", "smooth_stone_slab", "wooden_door", "chest", "glass", "oak_leaves", "oak_fence", "ladder", "scaffolding", "trapdoor", "snow_layer",
            "farmland", "bed", "anvil", "hopper", "oak_hanging_sign", "piston", "enchanting_table", "ender_chest", "web", "cake", "bell", "iron_bars", "decorated_pot"];
        foreach (var name in harmless)
        {
            Assert.True(Blocks.ByName(name) is not null, name);
            server.World.SetBlock(8, Floor, 8, Blocks.ByName(name)!);
            server.World.SetBlock(8, Floor + 1, 8, Blocks.ByName(name)!);
            Assert.True(Lost(player, 60) == 0, name);
        }
        // Only the head covered: the client crawls out.
        server.World.SetBlock(8, Floor, 8, Blocks.Air);
        server.World.SetBlock(8, Floor + 1, 8, Blocks.ByName("stone")!);
        Assert.Equal(0, Lost(player, 60));
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("sand")!);
        Assert.Equal(0, Lost(player, 20)); // a second to get out
        Assert.Equal(2, Lost(player, 20));
    }

    [Fact]
    public void Powder_snow_freezes_after_seven_seconds_but_leather_keeps_warm()
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("powder_snow")!);
        Assert.Equal(0, Lost(player, 130));
        Assert.Equal(2, Lost(player, 80));
        player.Inventory.Armour[3] = ItemStack.Of("leather_boots");
        Assert.Equal(0, Lost(player, 200));
    }

    [Fact]
    public void Berry_bushes_prick_who_moves_and_wither_roses_wither()
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.Get("sweet_berry_bush", ("growth", 3)));
        Lost(player, 10);
        Assert.Equal(0, Lost(player, 20));
        player.Position = (8.6f, player.Position.Y, 8.5f);
        Assert.Equal(1, Lost(player, 10));

        server.World.SetBlock(8, Floor, 8, Blocks.ByName("wither_rose")!);
        Assert.InRange(Lost(player, 100), 1, 3);
        Assert.NotNull(player.GetEffect(EffectType.Wither));
    }

    [Fact]
    public void Enchantment_ids_are_mojangs_and_old_items_still_load()
    {
        Assert.Equal([37, 38, 39, 40, 41], new[] { "swift_sneak", "wind_burst", "density", "breach", "lunge" }.Select(n => Enchanting.ByName(n)!.Id));
        Assert.Null(Enchanting.ByName("sweeping"));
        Assert.Equal(27, Enchanting.ByName("minecraft:binding")!.Id);
        Assert.Equal(28, Enchanting.ByName("vanishing")!.Id);
        Assert.Equal(3, Enchanting.Level(Enchanting.With(ItemStack.Of("iron_leggings")!, [(38, 3)]), "swift_sneak"));
        Assert.Equal(2, Enchanting.Level(Enchanting.With(ItemStack.Of("mace")!, [(41, 2)]), "breach"));
        Assert.Equal(60, Durability.Max(ItemStack.Of("wooden_spear")));
        Assert.Equal(2030, Durability.Max(ItemStack.Of("netherite_spear")));
    }

    [Fact]
    public void Turtle_master_gives_both_effects_and_potions_work_on_mobs()
    {
        Assert.Equal([EffectType.Slowness, EffectType.Resistance], StatusEffects.AllFromPotionMeta(37).Select(e => e.Type));
        var (server, _) = Arena();
        var zombie = server.Mobs.Spawn(MobKind.Zombie, 4.5, Floor, 4.5)!;
        var cow = server.Mobs.Spawn(MobKind.Cow, 12.5, Floor, 12.5)!;
        server.Mobs.AddEffect(zombie, new EffectInstance(EffectType.InstantHealth));
        Assert.Equal(14, zombie.Health);
        server.Mobs.AddEffect(zombie, new EffectInstance(EffectType.Poison));
        Assert.Null(zombie.Effects);
        server.Mobs.AddEffect(cow, new EffectInstance(EffectType.Resistance, 1));
        server.Mobs.Damage(cow, 5, null);
        Assert.Equal(7, cow.Health);
    }

    [Fact]
    public void Oozing_leaves_two_slimes()
    {
        var (server, _) = Arena();
        var cow = server.Mobs.Spawn(MobKind.Cow, 8.5, Floor, 12.5)!;
        server.Mobs.AddEffect(cow, new EffectInstance(EffectType.Oozing));
        server.Mobs.Damage(cow, 100, null);
        Assert.Equal(2, server.Mobs.All.Count(m => m.Kind == MobKind.Slime));
    }

    [Fact]
    public void Piercing_goes_through_one_more_mob_per_level()
    {
        var (server, player) = Arena();
        var cows = new[] { 10.5, 12.5, 14.5 }.Select(z => server.Mobs.Spawn(MobKind.Cow, 8.5, Floor, z)!).ToList();
        player.Pitch = 10;
        server.Projectiles.Fire(player, ProjectileManager.Arrow, 3, 2, piercing: 1);
        for (var i = 0; i < 6; i++)
            server.Projectiles.Tick();
        Assert.Equal([8f, 8f, 10f], cows.Select(p => p.Health));
    }
}
