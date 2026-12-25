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
using System.Reflection;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Vanilla details: what stands on a broken block falls, snow stacks, items merge, flyers float.</summary>
[Collection("Custom registries")] // registers custom blocks
public class BlockDetailsTests
{
    private const int Floor = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public int Sends;
        public void Send(byte[] batch) => Sends++;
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
            server.World.SetBlock(x, Floor - 1, z, Blocks.GrassBlock);
            for (var y = Floor; y < Floor + 6; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100)
        {
            Position = (8f, Floor + BedrockConnection.EyeHeight, 2f),
            IsInGame = true,
        };
        server.AddPlayer(player);
        return (server, player);
    }

    [Fact]
    public void A_saved_custom_block_keeps_its_states_when_its_block_gains_one()
    {
        foreach (var open in new object[] { 0, 1 })
            Blocks.RegisterCustom("test:lidded", new OrderedDictionary<string, object> { ["test:rotation"] = 3, ["test:open"] = open });
        var loaded = Blocks.ByKeyOrClosest("test:lidded[test:rotation=3]"); // saved before "test:open" existed
        Assert.Equal(3, loaded!.States["test:rotation"]);
        Assert.Equal(0, loaded.States["test:open"]);
        Assert.Null(Blocks.ByKeyOrClosest("test:gone[test:rotation=3]"));
    }

    [Fact]
    public void A_hidden_name_is_not_sent_at_all()
    {
        // A player's name shows even without the name flags: hiding it (hood) must send no name.
        var shown = Bedrokia.Protocol.PlayerPackets.SetPlayerData(1, "Pseudo", showName: true);
        var hidden = Bedrokia.Protocol.PlayerPackets.SetPlayerData(1, "Pseudo", showName: false);
        Assert.True(shown.AsSpan().IndexOf("Pseudo"u8) >= 0);
        Assert.True(hidden.AsSpan().IndexOf("Pseudo"u8) < 0);
    }

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(20, 0.8f)] // full diamond, vanilla
    [InlineData(26, 0.86f)] // stronger custom armour: 1 % a point above 20
    [InlineData(60, 0.9f)] // never more than 90 %
    public void Armour_reduces_as_vanilla_up_to_diamond_then_a_little_more(int points, float reduction) =>
        Assert.Equal(reduction, Bedrokia.Server.Network.BedrockConnection.ArmourReduction(points), 3);

    [Fact]
    public void A_sugar_cane_column_breaks_from_its_base()
    {
        var (server, _) = Arena();
        var cane = Blocks.ByName("reeds")!;
        for (var y = Floor; y < Floor + 3; y++)
            server.World.SetBlock(4, y, 4, cane);
        server.World.SetBlock(6, Floor, 4, Blocks.ByName("poppy")!);

        server.SetBlockAndUpdate(4, Floor - 1, 4, Blocks.Air); // the ground under the cane goes
        server.SetBlockAndUpdate(6, Floor - 1, 4, Blocks.Air); // and under the flower

        for (var y = Floor; y < Floor + 3; y++)
            Assert.True(server.World.GetBlock(4, y, 4)!.IsAir, $"cane left at y {y}");
        Assert.True(server.World.GetBlock(6, Floor, 4)!.IsAir);
        Assert.Equal(4, server.World.DroppedItems.All.Sum(i => i.Stack.Count)); // 3 sugar canes and a poppy
    }

    [Fact]
    public void Snow_layers_stack_up_to_eight()
    {
        var (server, player) = Arena();
        server.Config.SpawnProtection = 0; // the arena is next to the world spawn
        server.World.SetBlock(4, Floor, 4, Blocks.SnowLayer);
        player.Inventory.Main[player.Inventory.SelectedSlot] = ItemStack.Of("snow_layer", 10);
        var use = typeof(BedrockConnection).GetMethod("UseSpecialItemOn", BindingFlags.NonPublic | BindingFlags.Instance)!;
        for (var i = 0; i < 9; i++)
            use.Invoke(player, ["snow_layer", server.World.GetBlock(4, Floor, 4)!, 4, Floor, 4, 1]);
        Assert.Equal(7, Convert.ToInt32(server.World.GetBlock(4, Floor, 4)!.States["height"])); // 8 layers, not more
        Assert.Equal(3, player.Inventory.Held!.Count);
    }

    [Fact]
    public void Items_on_the_ground_merge()
    {
        var (server, _) = Arena();
        for (var i = 0; i < 5; i++)
            server.DropItem(ItemStack.Of("dirt")!, 4.5f + i * 0.1f, Floor, 4.5f, velocity: (0, 0, 0));
        for (var t = 0; t < 40; t++)
            server.World.DroppedItems.Tick();
        server.World.DroppedItems.Merge(0);
        var item = Assert.Single(server.World.DroppedItems.All);
        Assert.Equal(5, item.Stack.Count);
    }

    [Fact]
    public void Flying_mobs_are_sent_without_gravity()
    {
        var (server, _) = Arena();
        var bat = server.Mobs.Spawn(MobKind.Bat, 4.5, Floor + 3, 4.5)!;
        var cow = server.Mobs.Spawn(MobKind.Cow, 6.5, Floor, 4.5)!;
        Assert.Equal(0, bat.Flags & EntityPackets.FlagGravity);
        Assert.NotEqual(0, cow.Flags & EntityPackets.FlagGravity);
    }

    [Fact]
    public void Breaking_in_the_air_is_five_times_slower_as_in_PocketMine()
    {
        var (_, player) = Arena();
        var dirt = Blocks.ByName("dirt")!;
        var onGround = player.BreakProgressPerTick(dirt);
        player.Position = (8f, Floor + 3 + BedrockConnection.EyeHeight, 2f); // jumping: air under the feet
        Assert.Equal(onGround / 5, player.BreakProgressPerTick(dirt), 5);
    }

    [Fact]
    public void Tnt_in_water_breaks_nothing_and_obsidian_resists()
    {
        var (server, _) = Arena();
        var dirt = Blocks.ByName("dirt")!;
        server.World.SetBlock(4, Floor, 4, Blocks.Water);
        server.World.SetBlock(5, Floor, 4, dirt);
        server.Explode(4.5, Floor + 0.1, 4.5, 4);
        Assert.Equal(dirt, server.World.GetBlock(5, Floor, 4)); // the water took the blast

        var obsidian = Blocks.ByName("obsidian")!;
        server.World.SetBlock(10, Floor, 10, obsidian);
        server.World.SetBlock(12, Floor, 10, dirt);
        server.Explode(11.5, Floor + 0.1, 10.5, 4);
        Assert.Equal(obsidian, server.World.GetBlock(10, Floor, 10));
        Assert.True(server.World.GetBlock(12, Floor, 10)!.IsAir);
    }

    [Fact]
    public void Water_flows_from_the_source_towards_its_spread()
    {
        var (server, _) = Arena();
        var flowing = Blocks.ByKey(new BlockType(0, "minecraft:flowing_water", new OrderedDictionary<string, object> { ["liquid_depth"] = 2 }).Key)!;
        server.World.SetBlock(4, Floor, 4, Fluids.Source("water"));
        server.World.SetBlock(5, Floor, 4, flowing);
        var (x, _, z) = Fluids.Flow(server.World, 4, Floor, 4);
        Assert.True(x > 0.9 && Math.Abs(z) < 0.1, $"flow {x} {z}");
        Assert.Equal((0, 0, 0), Fluids.Flow(server.World, 8, Floor, 8)); // no water
    }

    [Fact]
    public void A_firework_with_a_star_bursts_up_high_and_hurts_who_is_close()
    {
        var (server, player) = Arena();
        var star = new OrderedDictionary<string, object> { ["FireworkType"] = (byte)0, ["FireworkColor"] = new byte[] { 1 } };
        var rocket = new ItemStack(ItemStack.Of("firework_rocket")!.Type, 1, 0, 0, new OrderedDictionary<string, object>
        {
            ["Fireworks"] = new OrderedDictionary<string, object> { ["Flight"] = (byte)1, ["Explosions"] = new Bedrokia.Protocol.NbtList(10, [star]) },
        });
        server.World.SetBlock(8, Floor + 4, 2, Blocks.Stone); // a ceiling: it bursts right above the player
        server.LaunchFirework(8.5, Floor, 2.5, rocket);
        var health = player.Health;
        for (var i = 0; i < 40; i++)
            server.Tick();
        Assert.True(player.Health < health, "burst within 5 blocks");

        player.SetHealth();
        server.LaunchFirework(14.5, Floor, 14.5, rocket); // far away
        for (var i = 0; i < 40; i++)
            server.Tick();
        Assert.Equal(player.CurrentMaxHealth, player.Health);
    }

    [Theory]
    [InlineData("water", false)]
    [InlineData("slime", false)]
    [InlineData("grass_block", true)]
    public void Falling_hurts_on_the_ground_but_not_into_water_or_onto_slime(string landing, bool hurts)
    {
        var (server, player) = Arena();
        server.World.SetBlock(8, Floor - 1, 2, Blocks.ByName(landing)!);
        if (landing == "water")
            server.World.SetBlock(8, Floor, 2, Blocks.Water); // landing in the water
        void Move(float feet)
        {
            var w = new Bedrokia.Protocol.BedrockWriter().Float32(0).Float32(0).Float32(8.5f).Float32(feet + BedrockConnection.EyeHeight).Float32(2.5f);
            var reader = new Bedrokia.Protocol.BedrockReader(w.ToArray());
            player.OnPlayerAuthInput(ref reader);
        }
        var health = player.Health;
        for (var y = Floor + 12; y >= Floor; y--)
            Move(y);
        Move(Floor); // still: landed
        Assert.Equal(hurts, player.Health < health);
    }

    [Fact]
    public void Obsidian_breaks_after_obsidian_durability_explosions()
    {
        var (server, _) = Arena();
        server.Config.ObsidianDurability = 3;
        var obsidian = Blocks.ByName("obsidian")!;
        server.World.SetBlock(10, Floor, 10, obsidian);
        server.Explode(11.5, Floor + 0.1, 10.5, 4);
        server.Explode(11.5, Floor + 0.1, 10.5, 4);
        Assert.Equal(obsidian, server.World.GetBlock(10, Floor, 10));
        server.Explode(11.5, Floor + 0.1, 10.5, 4);
        Assert.True(server.World.GetBlock(10, Floor, 10)!.IsAir);
    }

    [Fact]
    public void Pvp_reach_refuses_far_hits_but_counts_where_the_victim_just_was()
    {
        var (server, attacker) = Arena();
        var victim = new BedrockConnection(server, new FakeTransport(), 101) { Position = (8f, Floor + BedrockConnection.EyeHeight, 5f), IsInGame = true };
        server.AddPlayer(victim);
        Assert.True(attacker.InReach(victim)); // 3 blocks
        victim.Position = (8f, Floor + BedrockConnection.EyeHeight, 9f);
        Assert.False(attacker.InReach(victim)); // 7 blocks, never closer
        victim.Position = (8f, Floor + BedrockConnection.EyeHeight, 5f);
        victim.TickHealth(); // remembered at 3 blocks...
        victim.Position = (8f, Floor + BedrockConnection.EyeHeight, 9f);
        Assert.True(attacker.InReach(victim)); // ...what a laggy attacker still sees
    }

    [Fact]
    public void Splash_potions_are_thrown_slower_than_snowballs()
    {
        var (server, player) = Arena();
        var potion = server.Projectiles.Launch(player, ProjectileManager.SplashPotion, potion: 21)!;
        var snowball = server.Projectiles.Launch(player, ProjectileManager.Snowball)!;
        Assert.Equal(0.5f, potion.Velocity.Length(), 3);
        Assert.Equal(1.5f, snowball.Velocity.Length(), 3);
    }

    [Theory]
    [InlineData("anvil", 0f, "east")] // looking south: across the look, as the client predicts (Dragonfly RotateLeft)
    [InlineData("damaged_anvil", 90f, "south")]
    [InlineData("furnace", 0f, "north")] // faces the player
    public void Placed_blocks_face_as_the_client_predicts(string block, float yaw, string facing)
    {
        var placed = BlockPlacement.Place(Blocks.ByName(block)!, 0, 64, 0, 1, 0, yaw, 0, (_, _, _) => true);
        Assert.Equal(facing, placed[0].Block.States["minecraft:cardinal_direction"]);
    }

    [Theory]
    [InlineData("chiseled_bookshelf", 1, 2)] // looking south: the front looks north
    [InlineData("decorated_pot", 1, 2)]
    [InlineData("bell", 1, 2)]
    [InlineData("bell", 4, 1)] // on the west side of a wall, away from it
    [InlineData("tripwire_hook", 4, 1)]
    public void Blocks_with_a_direction_show_their_front(string block, int face, int direction)
    {
        var placed = BlockPlacement.Place(Blocks.ByName(block)!, 0, 64, 0, face, 0, 0f, 0, (_, _, _) => true);
        Assert.Equal(direction, Convert.ToInt32(placed[0].Block.States["direction"]));
    }

    [Fact]
    public void A_new_name_on_the_anvil_keeps_the_lore_and_the_tags()
    {
        var key = ItemStack.Of("paper")!.WithName("Old", "line");
        key.Nbt!["Lock"] = "abc";
        var named = Anvil.Combine(key, null, "New")!.Value.Result;
        Assert.Equal("New", named.CustomName);
        Assert.Equal("abc", named.Nbt!["Lock"]);
        Assert.Equal(["line"], ((Bedrokia.Protocol.NbtList)((OrderedDictionary<string, object>)named.Nbt["display"])["Lore"]).Values);
    }

    [Fact]
    public void Custom_blocks_with_a_rotation_face_the_player_as_with_Customies()
    {
        var id = "test:rotating_" + Guid.NewGuid().ToString("N")[..8];
        Bedrokia.Server.Game.Custom.Blocks.CustomBlockBuilder.Create(id).WithProperty("test:rotation", 2, 3, 4, 5).Register();
        var placed = BlockPlacement.Place(Blocks.ByName(id)!, 0, 64, 0, 1, 0, 0f, 0, (_, _, _) => true); // looking south
        Assert.Equal(2, Convert.ToInt32(placed[0].Block.States["test:rotation"])); // its front looks north, at the player
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(false, true)] // as AntaCore's furnaces
    public void A_custom_furnace_cooks_like_a_furnace_but_faster(object off, object on)
    {
        var (server, _) = Arena();
        var id = "test:fast_furnace_" + Guid.NewGuid().ToString("N")[..8];
        Bedrokia.Server.Game.Custom.Blocks.CustomBlockBuilder.Create(id).WithProperty("test:lit", off, on).Register();
        server.RegisterFurnace(id, 6); // AntaCore's netherite furnace
        var block = Blocks.ByName(id)!;
        server.World.SetBlock(4, Floor, 4, block);
        var furnace = BlockEntity.For(block)!;
        server.World.SetBlockEntity(4, Floor, 4, furnace);
        furnace.Items![0] = ItemStack.Of("raw_iron");
        furnace.Items[1] = ItemStack.Of("coal");
        server.WatchFurnace(4, Floor, 4, server.World);
        for (var i = 0; i < 25; i++) // a vanilla furnace takes 200 ticks
            server.TickFurnaces();
        Assert.Equal("minecraft:iron_ingot", furnace.Items[2]?.Type.Name);
        Assert.Equal(on, server.World.GetBlock(4, Floor, 4)!.States["test:lit"]); // lit while it burns
        furnace.Items[1] = null;
        furnace.BurnTicks = 0;
        server.TickFurnaces();
        Assert.Equal(off, server.World.GetBlock(4, Floor, 4)!.States["test:lit"]);
    }

    [Theory]
    [InlineData(1f, 100)]
    [InlineData(1.25f, 150)] // 1 + 2 x 0.25 cook ticks a tick
    [InlineData(1.5f, 200)]
    [InlineData(6f, 1100)]
    public void A_fractional_furnace_speed_is_right_on_average(float speed, int cooked) =>
        Assert.Equal(cooked, Enumerable.Range(0, 100).Sum(burn => BedrokiaServer.CookStep(speed, burn)));

    [Fact]
    public void A_custom_block_resists_explosions_by_its_own_value()
    {
        var (server, _) = Arena();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        BlockType Make(string name, float resistance)
        {
            Bedrokia.Server.Game.Custom.Blocks.CustomBlockBuilder.Create(name + suffix).WithBlastResistance(resistance).Register();
            return Blocks.ByName(name + suffix)!;
        }
        var (strong, crop) = (Make("test:strong_", 1200), Make("test:crop_", 0));
        Assert.Equal(1200, BedrokiaServer.BlastResistance(strong));
        Assert.Equal(float.PositiveInfinity, BedrokiaServer.BlastResistance(Blocks.ByName("light_block_15")!)); // hardness 0, but never broken
        server.World.SetBlock(10, Floor, 10, strong);
        server.World.SetBlock(12, Floor, 10, crop);
        server.Explode(11.5, Floor + 0.1, 10.5, 3.4);
        Assert.Equal(strong, server.World.GetBlock(10, Floor, 10));
        Assert.True(server.World.GetBlock(12, Floor, 10)!.IsAir);
    }

    [Fact]
    public void Experience_orbs_fall_merge_and_fly_to_the_player()
    {
        var (server, player) = Arena();
        var orbs = server.World.ExperienceOrbs;
        void Tick(int count)
        {
            for (var i = 0; i < count; i++)
            {
                server.CurrentTick++;
                orbs.Tick();
            }
        }
        player.Position = (1.5f, Floor + BedrockConnection.EyeHeight, 1.5f);
        server.DropExperience(10, 12.5, Floor + 1, 12.5);
        Assert.Equal([7, 3], orbs.All.Select(o => o.Points));
        orbs.Teleport(orbs.All[0], 12.5, Floor + 1, 12.5);
        orbs.Teleport(orbs.All[1], 12.5, Floor + 1, 12.5);
        Tick(60); // more than 8 blocks away: they lie on the ground, as one
        Assert.Equal(10, Assert.Single(orbs.All).Points);
        Assert.Equal(Floor, orbs.All[0].Y, 3);
        Assert.Equal((0, 0f), (player.ExperienceLevel, player.ExperienceProgress));

        player.Position = (9.5f, Floor + BedrockConnection.EyeHeight, 12.5f);
        Tick(100);
        Assert.Empty(orbs.All);
        Assert.Equal(1, player.ExperienceLevel); // 7 for the first level, 3 left

        server.DropExperience(1, 3.5, Floor + 1, 3.5);
        Tick(6100);
        Assert.Empty(orbs.All);
    }

    [Fact]
    public void Dying_drops_a_part_of_the_experience()
    {
        var (server, player) = Arena();
        player.SetExperienceLevel(5);
        player.Damage(1000, 0, 0, armour: false);
        Assert.True(player.Dead);
        Assert.Equal((0, 35), (player.ExperienceLevel, server.World.ExperienceOrbs.All.Sum(o => o.Points)));
    }

    [Fact]
    public void Furnace_menus_share_the_furnace_and_close_with_it()
    {
        var (server, player) = Arena();
        server.World.SetBlock(4, Floor, 4, Blocks.ByName("furnace")!);
        Assert.Null(server.FurnaceMenu(server.World, 5, Floor, 4, "", 5, "x"));
        var one = server.FurnaceMenu(server.World, 4, Floor, 4, "", 5, "x")!;
        var two = server.FurnaceMenu(server.World, 4, Floor, 4, "", 5, "x")!;
        Assert.Equal(5, one.Inventory.Size);
        one.Inventory[0] = ItemStack.Of("raw_iron");
        one.Inventory[1] = ItemStack.Of("coal");
        one.Inventory[3] = ItemStack.Of("dirt"); // an icon: this window's only
        Assert.Same(one.Inventory[0], two.Inventory[0]);
        Assert.Null(two.Inventory[3]);
        Assert.True(one.Allows(new MenuClick(player, 0, null, null)));
        Assert.False(one.Allows(new MenuClick(player, 3, null, null)));

        server.ContainerChanged(server.World, 4, Floor, 4);
        for (var i = 0; i < 200; i++)
            server.TickFurnaces();
        Assert.Equal("minecraft:iron_ingot", two.Inventory[2]?.Type.Name);

        player.SendMenu(one);
        server.World.SetBlock(4, Floor, 4, Blocks.Air);
        Assert.Null(player.OpenMenu);
        Assert.False(two.Allows(new MenuClick(player, 2, null, null)));
    }

    [Fact]
    public void A_menu_of_any_size_opens_on_the_invisible_inventory_holder()
    {
        Assert.True(ActorIdentifiers.Packet.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(ActorIdentifiers.InventoryHolder)) > 0);
        var (_, player) = Arena();
        var menu = new InventoryMenu("Netherite Chest", 144, "§a§n§t§a");
        Assert.Equal(144, menu.Inventory.Size);
        player.SendMenu(menu);
        Assert.Same(menu, player.OpenMenu);
    }

    [Fact]
    public void Refreshing_a_menu_sends_only_the_slots_that_changed()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var transport = new FakeTransport();
        var player = new BedrockConnection(server, transport, 100) { IsInGame = true };
        var menu = new InventoryMenu("Shop", 135, "x");
        void Draw(string amount)
        {
            for (var i = 0; i < 100; i++) menu.Inventory[i] = ItemStack.Of("stone")!.WithName("Button " + i);
            menu.Inventory[39] = ItemStack.Of("stone")!.WithName(amount);
        }
        int Sent(Action change)
        {
            change();
            var before = transport.Sends;
            player.RefreshMenu();
            return transport.Sends - before;
        }
        Draw("1");
        player.SendMenu(menu);
        Ticks(server, 60);
        Assert.NotNull(player.Inventory.OpenContainer);
        var id = menu.Inventory[5]!.NetworkId;
        Assert.Equal(0, Sent(() => Draw("1"))); // drawn again, nothing new
        Assert.Equal(id, menu.Inventory[5]!.NetworkId); // the client still knows it by this id
        Assert.Equal(1, Sent(() => Draw("2")));
        Assert.Equal(1, Sent(() => { player.Inventory.MenuListener!(7, null, null); Draw("2"); })); // the client moved it: sent again
        Assert.Equal(1, Sent(() => menu.Inventory[5] = null));
        Assert.Equal(0, Sent(() => { }));
    }

    [Theory]
    [InlineData(true, new[] { 3, 4 })]
    [InlineData(false, new[] { 3 })] // items may move in this one: a request out of step changes nothing
    public void A_second_click_sent_before_the_answer_to_the_first_reaches_a_menu_of_buttons(bool buttons, int[] expected)
    {
        var (server, player) = Arena();
        List<int> clicks = [];
        var menu = new InventoryMenu("Shop", 9, "x") { Buttons = buttons, Listener = c => { clicks.Add(c.Slot); return false; } };
        for (var i = 0; i < 9; i++) menu.Inventory[i] = ItemStack.Of("stone")!.WithName("Button " + i);
        player.SendMenu(menu);
        Ticks(server, 60);
        void Request(int id, uint variant, bool counted, params (byte Container, byte Slot, int Stack)[] slots)
        {
            var w = new BedrockWriter().VarInt32(id).VarUInt32(1).VarUInt32(variant).Byte(0);
            if (counted) w.Byte(1);
            foreach (var (container, slot, stack) in slots) w.Byte(container).Bool(false).Byte(slot).Int32(stack);
            w.VarUInt32(0).Int32(0);
            var reader = new BedrockReader(w.ToArray());
            player.Inventory.HandleRequest(ref reader, GameMode.Survival, _ => { });
        }
        Request(-1, 0, true, (7, 3, menu.Inventory[3]!.NetworkId), (59, 0, 0)); // taken with the cursor
        Request(-3, 2, false, (59, 0, -1), (7, 4, menu.Inventory[4]!.NetworkId)); // what the client still holds, against the next button
        Assert.Equal(expected, clicks);
        Assert.Null(player.Inventory.Ui[0]);
        Assert.Equal("Button 4", menu.Inventory[4]!.CustomName);
    }

    [Fact]
    public void Many_blocks_shown_at_once_go_one_packet_per_sub_chunk()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var transport = new FakeTransport();
        var player = new BedrockConnection(server, transport, 100);
        var blocks = new List<(int, int, int, BlockType)>();
        for (var x = 0; x < 16; x++)
        for (var y = 0; y < 32; y++) // two sub-chunks high
        for (var z = 0; z < 16; z++)
            blocks.Add((x, y, z, Blocks.Air));
        player.ShowBlocks(blocks);
        Assert.Equal(2, transport.Sends); // 8192 blocks, 2 packets (outside a tick each packet goes out by itself)
    }

    private static void Ticks(BedrokiaServer server, int count)
    {
        for (var i = 0; i < count; i++)
        {
            server.CurrentTick++;
            server.TickBlocks();
        }
    }

    private static void Receive(BedrockConnection player, uint id, Action<Bedrokia.Protocol.BedrockWriter> write)
    {
        var w = new Bedrokia.Protocol.BedrockWriter();
        write(w);
        var reader = new Bedrokia.Protocol.BedrockReader(w.ToArray());
        player.HandleInGamePacket(id, ref reader);
    }

    // action 0: on the block, 1: in the air
    private static void Click(BedrockConnection player, int action) => Receive(player, Bedrokia.Protocol.PacketId.InventoryTransaction, w => w
        .VarInt32(0).Bool(false).VarUInt32(2).VarUInt32(0).VarInt32(action).Byte(0).BlockPos(4, Floor, 4)
        .Byte(1).VarInt32(0).Byte(0).Int16(0).UInt16(0).VarUInt32(0).Bool(false).VarUInt32(0).VarUInt32(0));

    [Fact]
    public void Every_block_of_the_creative_menu_can_be_placed()
    {
        var (server, player) = Arena();
        server.Config.SpawnProtection = 0;
        player.SetGameMode(GameMode.Creative);
        List<string> missing = [];
        foreach (var item in Items.CreativeTemplates)
        {
            var name = item.Type.Name["minecraft:".Length..];
            var placed = BedrockConnection.PlacedBlock(item);
            if (!name.EndsWith("_cushion") && (placed is null || placed.IsAir))
                continue;
            var done = false;
            // On the ground it wants, against a wall, under a ceiling, on water.
            foreach (var (ground, face) in new[] { ("grass_block", 1), ("grass_block", 3), ("grass_block", 0), ("sand", 1), ("farmland", 1), ("soul_sand", 1), ("water", 1), ("end_stone", 1), ("crimson_nylium", 1), ("warped_nylium", 1), ("jungle_log", 3), ("netherrack", 1) })
            {
                for (var x = 2; x < 7; x++) for (var z = 2; z < 7; z++) for (var y = Floor; y < Floor + 6; y++) server.World.SetBlock(x, y, z, Blocks.Air);
                server.World.SetBlock(4, Floor + 2, 4, Blocks.ByName(ground)!);
                if (name == "kelp") server.World.SetBlock(4, Floor + 3, 4, Blocks.ByName("water")!);
                if (ground == "sand") server.World.SetBlock(3, Floor + 2, 4, Blocks.ByName("water")!);
                player.Position = (8f, Floor + BedrockConnection.EyeHeight, 8f);
                player.Inventory.Main[player.Inventory.SelectedSlot] = item.Split(1);
                string World() => string.Join(",", from x in Enumerable.Range(2, 5) from y in Enumerable.Range(Floor, 6) from z in Enumerable.Range(2, 5) select server.World.GetBlock(x, y, z)!.NetworkId);
                var (before, vehicles) = (World(), server.Vehicles.All.Count);
                Receive(player, Bedrokia.Protocol.PacketId.InventoryTransaction, w => w.VarInt32(0).Bool(false).VarUInt32(2).VarUInt32(0).VarInt32(0).Byte(0)
                    .BlockPos(4, Floor + 2, 4).Byte((byte)face).VarInt32(0).Byte(0).Int16(item.Type.RuntimeId).UInt16(1).VarUInt32(0).Bool(false).VarUInt32(item.Block?.NetworkId ?? 0).VarUInt32(0));
                if (World() != before || server.Vehicles.All.Count != vehicles) { done = true; break; }
            }
            if (!done) missing.Add(name);
        }
        Assert.True(missing.Count == 0, string.Join(' ', missing));
    }

    [Fact]
    public void One_press_on_a_block_opens_its_menu_or_form_once()
    {
        var (server, player) = Arena();
        server.World.SetBlock(4, Floor, 4, Blocks.Stone);
        int menus = 0, forms = 0;
        var form = false;
        server.Events.PlayerInteractBlock += e =>
        {
            e.Cancel();
            if (form) { forms++; player.SendForm(new Bedrokia.Server.Game.Ui.Forms.SimpleForm("Form")); }
            else { menus++; player.SendMenu(new InventoryMenu("Menu", 5, "x")); }
        };
        Click(player, 0);
        var opened = player.OpenMenu;
        Click(player, 0);
        Ticks(server, 5);
        Click(player, 0);
        Assert.Equal(1, menus);
        Assert.Same(opened, player.OpenMenu);

        Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(player.WindowContainer).Byte(0).Bool(false));
        Assert.Null(player.OpenMenu);
        Click(player, 0); // closed: it opens again at once
        Assert.Equal(2, menus);
        player.CloseWindow();

        form = true;
        Click(player, 0);
        Click(player, 0);
        Assert.Equal((1, 1), (forms, player.ActiveFormCount));
    }

    [Fact]
    public void A_menu_opened_from_a_menu_waits_for_the_client_to_close_the_first()
    {
        var (server, player) = Arena();
        player.SendMenu(new InventoryMenu("One", 5, "x"));
        Ticks(server, 3);
        Assert.NotNull(player.Inventory.OpenContainer);
        var two = new InventoryMenu("Two", 5, "x");
        player.SendMenu(two);
        Ticks(server, 10);
        Assert.Null(player.Inventory.OpenContainer); // the client has not answered yet
        Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(player.WindowContainer).Byte(0).Bool(true));
        Ticks(server, 2);
        Assert.Same(two.Inventory, player.Inventory.OpenContainer?.Items);

        var three = new InventoryMenu("Three", 5, "x");
        player.SendMenu(three);
        Ticks(server, 25); // no answer at all: it opens anyway
        Assert.Same(three.Inventory, player.Inventory.OpenContainer?.Items);
    }

    [Fact]
    public void A_window_closed_too_fast_does_not_close_the_next_one_and_the_inventory_opens_again()
    {
        var (server, player) = Arena();
        void Close(byte window) => Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(window).Byte(0).Bool(false));
        player.SendMenu(new InventoryMenu("One", 5, "x"));
        Ticks(server, 3);
        var first = player.WindowContainer;
        var two = new InventoryMenu("Two", 5, "x");
        player.SendMenu(two); // a click changes the menu while the player closes the first
        Close(first);
        Ticks(server, 3);
        Assert.NotEqual(first, player.WindowContainer);
        Close(first); // the answer to the server's own close, after the second opened
        Assert.Same(two, player.OpenMenu);
        Assert.Same(two.Inventory, player.Inventory.OpenContainer?.Items);
        Close(player.WindowContainer);
        Assert.Null(player.OpenMenu);

        // The inventory the client refused: it waits for the server to close it.
        var closed = 0;
        server.Events.DataPacketSend += e => closed += e.PacketId == Bedrokia.Protocol.PacketId.ContainerClose ? 1 : 0;
        Receive(player, Bedrokia.Protocol.PacketId.Interact, w => w.Byte(6).VarUInt64(0).Bool(false));
        Close(0xFF);
        Assert.Equal(1, closed);
        Close(0xFF); // nothing is open: no close, the client rejects one
        Assert.Equal(1, closed);
    }

    [Fact]
    public void A_menu_refused_because_the_chat_was_open_is_closed_then_shown_again()
    {
        var (server, player) = Arena();
        var closed = 0;
        var menu = new InventoryMenu("Menu", 5, "x") { OnClose = _ => closed++ };
        player.SendMenu(menu);
        void Refuse() => Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(0xFF).Byte(0).Bool(false));
        void Answer() => Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(player.WindowContainer).Byte(0).Bool(true));
        for (var i = 0; i < 3; i++)
        {
            Ticks(server, 4);
            Assert.Same(menu.Inventory, player.Inventory.OpenContainer?.Items);
            Refuse();
            Assert.Null(player.Inventory.OpenContainer);
            Assert.Equal((menu, 0), (player.OpenMenu, closed)); // the plugin does not see it
            Answer();
        }
        Ticks(server, 4);
        Refuse(); // again and again: given up
        Assert.Equal((null, 1), (player.OpenMenu, closed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_chest_menu_refused_because_the_chat_was_open_is_shown_again_and_its_blocks_come_back(bool doubleChest)
    {
        var (server, player) = Arena();
        int closed = 0, restored = 0;
        server.Events.DataPacketSend += e => restored += e.PacketId == Bedrokia.Protocol.PacketId.UpdateBlock ? 1 : 0; // the fake chests go with their data, without this event
        var menu = new InventoryMenu("Menu", doubleChest) { OnClose = _ => closed++ };
        var blocks = doubleChest ? 2 : 1;
        player.SendMenu(menu);
        void Refuse()
        {
            restored = 0; // the ticks before may have changed other blocks
            Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(0xFF).Byte(0).Bool(false));
        }
        void Answer() => Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(player.WindowContainer).Byte(0).Bool(true));
        for (var i = 0; i < 3; i++)
        {
            Ticks(server, 4);
            Assert.Same(menu.Inventory, player.Inventory.OpenContainer?.Items);
            Refuse();
            Assert.Null(player.Inventory.OpenContainer);
            Assert.Equal((menu, 0, blocks), (player.OpenMenu, closed, restored)); // the plugin does not see it
            Answer();
        }
        Ticks(server, 4);
        Refuse(); // again and again: given up
        Assert.Equal((null, 1, blocks), (player.OpenMenu, closed, restored));
    }

    [Fact]
    public void A_refused_chest_menu_closed_or_sent_again_since_is_not_opened_by_the_earlier_try()
    {
        var (server, player) = Arena();
        var menu = new InventoryMenu("Menu");
        void Refuse()
        {
            player.SendMenu(menu);
            Ticks(server, 4);
            Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(0xFF).Byte(0).Bool(false));
            Receive(player, Bedrokia.Protocol.PacketId.ContainerClose, w => w.Byte(player.WindowContainer).Byte(0).Bool(true));
        }
        Refuse();
        player.CloseWindow();
        Ticks(server, 10);
        Assert.Null(player.OpenMenu);
        Assert.Null(player.Inventory.OpenContainer);

        Refuse();
        Ticks(server, 2);
        player.SendMenu(menu);
        Ticks(server, 2); // the refused one would open now, before the client has the new chest
        Assert.Null(player.Inventory.OpenContainer);
        Ticks(server, 2);
        Assert.Same(menu.Inventory, player.Inventory.OpenContainer?.Items);
    }

    [Fact]
    public void A_form_the_busy_client_refused_is_sent_again_for_a_while()
    {
        var (server, player) = Arena();
        Bedrokia.Server.Game.Ui.Forms.FormCancelReason? closed = null;
        var id = player.SendForm(new Bedrokia.Server.Game.Ui.Forms.SimpleForm("Form").OnClose((_, r) => closed = r));
        void Busy() => Receive(player, Bedrokia.Protocol.PacketId.ModalFormResponse, w => w.VarUInt32(id).Bool(false).Bool(true).Byte(1));
        Busy();
        Assert.Equal((null, 1), (closed, player.ActiveFormCount));
        Ticks(server, 70);
        Busy();
        Assert.Equal((Bedrokia.Server.Game.Ui.Forms.FormCancelReason.UserBusy, 0), (closed!.Value, player.ActiveFormCount));
    }
}
