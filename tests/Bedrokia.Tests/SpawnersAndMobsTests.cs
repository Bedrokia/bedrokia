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
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Spawners, golems, trading, bundles, gear of animals, trial chambers.</summary>
public class SpawnersAndMobsTests
{
    private const int Floor = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    // A flat floor under the open sky, at night.
    private static (BedrokiaServer Server, BedrockConnection Player) Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.World.Time = 18000;
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            server.World.SetBlock(x, Floor - 1, z, Blocks.GrassBlock);
            for (var y = Floor; y < Floor + 8; y++)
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

    // What a client would read, through our own reader.
    private static OrderedDictionary<string, object> RoundTrip(OrderedDictionary<string, object> nbt) =>
        Nbt.ReadAll(Nbt.Write(nbt, network: true), network: true)[0];

    [Fact]
    public void A_spawner_makes_its_mob_in_the_dark_up_to_six()
    {
        var (server, _) = Arena();
        var world = server.World;
        world.SetBlock(8, Floor, 8, Blocks.ByName("mob_spawner")!);
        Assert.True(server.SetSpawner(world, 8, Floor, 8, MobKind.Zombie));
        Assert.False(server.SetSpawner(world, 8, Floor, 8, MobKind.Zombie)); // the same egg is not used up
        var entity = world.GetBlockEntity(8, Floor, 8)!;

        void Burst()
        {
            for (var i = 0; i < 40; i++)
            {
                entity.CookTicks = 0;
                server.CurrentTick = 10;
                server.TickSpawners();
            }
        }

        world.SetBlock(8, Floor + 1, 8, Blocks.ByName("glowstone")!);
        Burst();
        Assert.Empty(server.Mobs.All); // lit

        world.SetBlock(8, Floor + 1, 8, Blocks.Air);
        server.Config.Difficulty = Difficulty.Peaceful;
        Burst();
        Assert.Empty(server.Mobs.All);

        server.Config.Difficulty = Difficulty.Normal;
        Burst();
        Assert.Equal(6, server.Mobs.All.Count(m => m.Kind == MobKind.Zombie));

        foreach (var mob in server.Mobs.All.ToList())
            mob.X = 500; // they left: room for more, but only with a player near
        server.Players[0].Position = (8f, Floor + 40, 2f);
        Burst();
        Assert.Equal(6, server.Mobs.All.Count);
    }

    [Fact]
    public void A_spawner_sends_the_tags_clients_know()
    {
        var (server, _) = Arena();
        server.World.SetBlock(8, Floor, 8, Blocks.ByName("mob_spawner")!);
        server.SetSpawner(server.World, 8, Floor, 8, MobKind.Villager);
        var nbt = RoundTrip(server.World.GetBlockEntity(8, Floor, 8)!.NetworkNbt(8, Floor, 8));
        Assert.Equal("MobSpawner", nbt["id"]);
        Assert.Equal("minecraft:villager_v2", nbt["EntityIdentifier"]);
        foreach (var key in new[] { "Delay", "MinSpawnDelay", "MaxSpawnDelay", "SpawnCount", "SpawnRange", "MaxNearbyEntities", "RequiredPlayerRange" })
            Assert.IsType<short>(nbt[key]);
        foreach (var key in new[] { "DisplayEntityWidth", "DisplayEntityHeight", "DisplayEntityScale" })
            Assert.IsType<float>(nbt[key]);
    }

    [Fact]
    public void Golems_are_built_from_blocks()
    {
        var (server, _) = Arena();
        var world = server.World;
        world.SetBlock(3, Floor, 3, Blocks.ByName("snow")!);
        world.SetBlock(3, Floor + 1, 3, Blocks.ByName("snow")!);
        world.SetBlock(3, Floor + 2, 3, Blocks.ByName("carved_pumpkin")!);
        Assert.True(server.TryBuildGolem(world, 3, Floor + 2, 3));

        foreach (var (x, y) in new[] { (8, 0), (8, 1), (7, 1), (9, 1) })
            world.SetBlock(x, Floor + y, 8, Blocks.ByName("iron_block")!);
        world.SetBlock(8, Floor + 2, 8, Blocks.ByName("lit_pumpkin")!);
        Assert.True(server.TryBuildGolem(world, 8, Floor + 2, 8));

        world.SetBlock(12, Floor, 12, Blocks.ByName("waxed_weathered_copper")!);
        world.SetBlock(12, Floor + 1, 12, Blocks.ByName("carved_pumpkin")!);
        Assert.True(server.TryBuildGolem(world, 12, Floor + 1, 12));

        Assert.Equal([MobKind.SnowGolem, MobKind.IronGolem, MobKind.CopperGolem], server.Mobs.All.Select(m => m.Kind));
        Assert.True(world.GetBlock(7, Floor + 1, 8)!.IsAir);
        Assert.Equal("minecraft:weathered_copper_chest", world.GetBlock(12, Floor, 12)!.Name);
        var golem = server.Mobs.All[2];
        Assert.Equal(2, golem.State.Oxidation);
        Assert.True(server.Mobs.Petrify(golem));
        Assert.Equal("minecraft:oxidized_copper_golem_statue", world.GetBlock(12, Floor + 1, 12)!.Name);
        Assert.IsType<int>(RoundTrip(world.GetBlockEntity(12, Floor + 1, 12)!.NetworkNbt(12, Floor + 1, 12))["Pose"]);
    }

    private static void Request(BedrockConnection player, int id, params Action<BedrockWriter>[] actions)
    {
        var w = new BedrockWriter().VarInt32(id).VarUInt32((uint)actions.Length);
        foreach (var action in actions)
            action(w);
        var reader = new BedrockReader(w.VarUInt32(0).Int32(0).ToArray());
        player.Inventory.HandleRequest(ref reader, GameMode.Survival, _ => { });
    }

    private static Action<BedrockWriter> Craft(uint recipe, byte times = 1) => w => w.VarUInt32(10).Byte(0).VarUInt32(recipe).Byte(times);

    private static Action<BedrockWriter> Take(int count, byte container, byte slot, int id, byte toContainer, byte toSlot, int toId = 0, int? dynamic = null, int? toDynamic = null) => w =>
    {
        w.VarUInt32(0).Byte(0).Byte((byte)count);
        Name(container, dynamic).Byte(slot).Int32(id);
        Name(toContainer, toDynamic).Byte(toSlot).Int32(toId);
        BedrockWriter Name(byte c, int? d) => d is { } value ? w.Byte(c).Bool(true).Int32(value) : w.Byte(c).Bool(false);
    };

    [Fact]
    public void Every_trade_and_loot_item_exists()
    {
        foreach (var row in Loot.Rows("trades.tsv"))
            foreach (var item in new[] { row[7], row[8], row[9] }.SelectMany(i => i.Split('|')).Where(i => i != ""))
                Assert.True(Loot.Make(item, Random.Shared) is not null, item);
        foreach (var item in Loot.Rows("loot.tsv").Select(r => r[5]).Where(i => i[0] != '@'))
            Assert.True(Loot.Make(item, Random.Shared) is not null, item);
    }

    [Fact]
    public void A_villager_takes_a_job_and_trades_without_duplication()
    {
        var (server, player) = Arena();
        server.World.SetBlock(5, Floor, 5, Blocks.ByName("smithing_table")!);
        var villager = server.Mobs.Spawn(MobKind.Villager, 7, Floor, 4, server.World)!;
        for (var i = 0; i < 101; i++)
        {
            (villager.X, villager.Y, villager.Z) = (7, Floor, 4); // it would walk away
            server.Mobs.Tick(server.CurrentTick++);
        }
        Assert.Equal("tool_smith", villager.State.Profession);
        Assert.Equal(10, villager.Variant);

        var offer = new TradeOffer
        {
            BuyA = Mob.SaveStack(ItemStack.Of("coal", 15))!, Sell = Mob.SaveStack(ItemStack.Of("emerald"))!, MaxUses = 2, Experience = 10, Multiplier = 0.05f,
        };
        villager.State.Offers = [offer];
        Assert.True(server.Mobs.Interact(player, villager));
        Assert.Same(villager, player.TradingWith);

        var ui = player.Inventory.Ui;
        ui[4] = ItemStack.Of("coal", 20);
        Request(player, -1, Craft(1), Take(1, 60, 50, -1, 59, 0));
        Assert.Equal((5, 1, 1), (ui[4]!.Count, ui[0]!.Count, offer.Uses));
        Request(player, -3, Craft(1), Take(1, 60, 50, -3, 59, 0, ui[0]!.NetworkId)); // too little coal
        Assert.Equal((5, 1, 1), (ui[4]!.Count, ui[0]!.Count, offer.Uses));
        ui[4] = ItemStack.Of("coal", 64);
        Request(player, -5, Craft(1, 2)); // more than what is left in stock
        Request(player, -7, Craft(1), Take(1, 60, 50, 12345, 59, 0)); // refused after the trade itself: all of it is undone
        Request(player, -9, Craft(2));
        Assert.Equal((64, 1, 1), (ui[4]!.Count, ui[0]!.Count, offer.Uses));

        player.CloseContainer(notifyClient: false);
        Assert.Null(player.TradingWith);
        Assert.Equal(2, villager.State.Level);
        Assert.True(villager.State.Offers.Count > 1);
        var saved = System.Text.Json.JsonSerializer.Deserialize<MobState>(System.Text.Json.JsonSerializer.Serialize(villager.State))!;
        Assert.Equal(15, saved.Offers[0].First!.Count);

        var nbt = RoundTrip(Trades.OffersNbt(villager.State.Offers, 2, progress: true));
        var recipes = ((NbtList)nbt["Recipes"]).Values.Cast<OrderedDictionary<string, object>>().ToList();
        Assert.Equal(villager.State.Offers.Count + 1, recipes.Count);
        Assert.Equal(1, recipes[0]["netId"]);
        Assert.IsType<float>(recipes[0]["priceMultiplierA"]);
        Assert.Equal((byte)1, recipes[0]["rewardExp"]);
        Assert.Equal((byte)15, ((OrderedDictionary<string, object>)recipes[0]["buyA"])["Count"]);
        Assert.IsType<short>(((OrderedDictionary<string, object>)recipes[0]["sell"])["Damage"]);
        Assert.Empty((OrderedDictionary<string, object>)recipes[0]["buyB"]);
        Assert.Equal(5, ((NbtList)nbt["TierExpRequirements"]).Values.Count);
    }

    [Fact]
    public void A_piglin_barters_for_a_gold_ingot()
    {
        var (server, player) = Arena();
        var piglin = server.Mobs.Spawn(MobKind.Piglin, 7, Floor, 4, server.World)!;
        player.Inventory.Main[0] = ItemStack.Of("gold_ingot", 2);
        Assert.True(server.Mobs.Interact(player, piglin));
        Assert.Equal(1, player.Inventory.Main[0]!.Count);
        for (var i = 0; i < 170; i++)
            server.Mobs.Tick(server.CurrentTick++);
        Assert.Null(piglin.Carried);
        Assert.NotEmpty(server.World.DroppedItems.All);
    }

    [Fact]
    public void Frostbites_cushions_and_sulfur_cubes()
    {
        var (server, player) = Arena();
        var frostbite = server.Mobs.Spawn(MobKind.Frostbite, 7, Floor, 4, server.World)!;
        Assert.Equal(24, frostbite.Health);
        var cube = server.Mobs.Spawn(MobKind.SulfurCube, 7, Floor, 4, server.World)!;
        player.Inventory.Main[0] = ItemStack.Of("tnt", 2);
        Assert.True(server.Mobs.Interact(player, cube));
        Assert.Equal((1, "minecraft:tnt"), (player.Inventory.Main[0]!.Count, cube.Carried!.Type.Name));
        server.Mobs.Interact(player, cube); // already full
        Assert.Equal(1, player.Inventory.Main[0]!.Count);
        Assert.Equal((Vehicle.Cushion, 15), VehicleManager.ForItem("minecraft:white_cushion"));
        Assert.Null(VehicleManager.ForItem("minecraft:stone"));
        Assert.True(ProjectileManager.IsThrowable(ItemStack.Of("ice_ball")));
        Assert.NotEmpty(ActorIdentifiers.Packet);
    }

    [Fact]
    public void A_bundle_stores_items_without_duplication()
    {
        var (_, player) = Arena();
        var items = player.Inventory.Main;
        items[0] = ItemStack.Of("red_bundle");
        items[1] = ItemStack.Of("stone", 64);
        items[2] = ItemStack.Of("ender_pearl", 16);
        items[3] = ItemStack.Of("shulker_box") ?? ItemStack.Of("undyed_shulker_box");
        var id = Bundles.IdOf(items[0]!);
        int Net(int slot) => items[slot]?.NetworkId ?? 0;

        Request(player, -1, Take(40, 28, 1, Net(1), 63, 0, 0, toDynamic: id));
        Assert.Equal((24, 40), (items[1]!.Count, items[0]!.Contents.Sum(i => i.Count)));
        Request(player, -3, Take(16, 28, 2, Net(2), 63, 0, 0, toDynamic: id)); // 6 fit
        Assert.Equal((16, 1), (items[2]!.Count, items[0]!.Contents.Count));
        Request(player, -5, Take(6, 28, 2, Net(2), 63, 1, 0, toDynamic: id));
        Assert.Equal((10, 2), (items[2]!.Count, items[0]!.Contents.Count));
        Request(player, -7, Take(1, 28, 3, Net(3), 63, 0, 0, toDynamic: id)); // no shulker box inside
        Request(player, -9, Take(1, 28, 0, Net(0), 63, 0, 0, toDynamic: id)); // nor itself
        Request(player, -11, Take(1, 63, 0, 999999, 28, 5, 0, dynamic: id)); // not the item the server has there
        Request(player, -13, Take(1, 63, 0, items[0]!.Contents[0].NetworkId, 28, 5, 0, dynamic: id + 1)); // no such bundle
        Assert.Equal((2, 46), (items[0]!.Contents.Count, items[0]!.Contents.Sum(i => i.Count)));
        Assert.Null(items[5]);

        // A refused request undoes what it did to the bundle.
        Request(player, -15, Take(40, 63, 0, items[0]!.Contents[0].NetworkId, 28, 5, 0, dynamic: id), Take(1, 28, 30, 5, 28, 6));
        Assert.Equal(46, items[0]!.Contents.Sum(i => i.Count));
        Assert.Null(items[5]);
        Request(player, -17, Take(40, 63, 0, items[0]!.Contents[0].NetworkId, 28, 5, 0, dynamic: id));
        Assert.Equal((40, 6, 1), (items[5]!.Count, items[0]!.Contents.Sum(i => i.Count), items[0]!.Contents.Count));

        // Saved with the item, and never sent as it is: the client gets the id and a container.
        var copy = new Inventory(36);
        PlayerData.Load(copy, PlayerData.Save(items));
        Assert.Equal(6, copy[0]!.Contents[0].Count);
        Assert.Equal(id, Bundles.IdOf(copy[0]!));
        var nbt = RoundTrip(Bundles.ClientNbt(items[0]!));
        Assert.Equal(id, Assert.IsType<int>(Assert.Single(nbt).Value));
        var packet = new BedrockReader(Bundles.ContentPacket(items[0]!));
        Assert.Equal((49u, 125u, 64u), (packet.VarUInt32(), packet.VarUInt32(), packet.VarUInt32()));
        player.SyncBundles();
    }

    [Fact]
    public void Animals_wear_armour_and_harnesses()
    {
        var (server, player) = Arena();
        void Hold(string item) => player.Inventory.Main[0] = ItemStack.Of(item);

        var wolf = server.Mobs.Spawn(MobKind.Wolf, 7, Floor, 4, server.World)!;
        Hold("wolf_armor");
        server.Mobs.Interact(player, wolf); // wild
        Assert.Null(wolf.Body);
        server.Mobs.Tame(wolf, player);
        server.Mobs.Interact(player, wolf);
        Assert.Null(player.Inventory.Main[0]);
        server.Mobs.Damage(wolf, 10, (0, 0), source: new DamageSource(DamageCause.Projectile));
        Assert.Equal((40f, 10), (wolf.Health, wolf.Body!.Damage));

        var ghast = server.Mobs.Spawn(MobKind.HappyGhast, 7, Floor, 4, server.World)!;
        server.Mobs.Interact(player, ghast);
        Assert.Null(player.Riding);
        Hold("red_harness");
        Assert.True(server.Mobs.Interact(player, ghast));
        Assert.True(server.Mobs.Interact(player, ghast));
        Assert.Same(ghast, player.Riding);
        server.Vehicles.Dismount(player);
        Hold("shears");
        Assert.True(server.Mobs.Interact(player, ghast));
        Assert.Null(ghast.Body);
        Assert.Contains(server.World.DroppedItems.All, i => i.Stack.Type.Name == "minecraft:red_harness");
    }

    [Fact]
    public void Trial_spawner_and_vault_give_their_loot_once()
    {
        var (server, player) = Arena();
        var world = server.World;
        void Run(int looks)
        {
            for (var i = 0; i < looks * 10; i++)
                server.Tick();
        }
        string? State(int x, string key) => world.GetBlock(x, Floor, 8)!.States[key].ToString();

        world.SetBlock(8, Floor, 8, Blocks.ByName("minecraft:trial_spawner")!);
        Assert.True(server.SetSpawner(world, 8, Floor, 8, MobKind.Pig));
        var nbt = Nbt.ReadAll(Nbt.Write(world.GetBlockEntity(8, Floor, 8)!.NetworkNbt(8, Floor, 8), network: true), network: true)[0];
        var spawn = Assert.IsType<OrderedDictionary<string, object>>(nbt["spawn_data"]);
        Assert.Equal("minecraft:pig", Assert.IsType<string>(spawn["TypeId"]));
        Assert.IsType<int>(spawn["Weight"]);
        var killed = 0;
        for (var i = 0; i < 200 && State(8, "trial_spawner_state") != "5"; i++)
        {
            Run(1);
            foreach (var pig in server.Mobs.All.Where(m => m.Kind == MobKind.Pig && m.Persistent && !m.Dead).ToList())
            {
                server.Mobs.Remove(pig);
                killed++;
            }
        }
        Assert.Equal("5", State(8, "trial_spawner_state"));
        Assert.Equal(6, killed);
        Assert.NotEmpty(world.DroppedItems.All);

        world.SetBlock(5, Floor, 8, Blocks.ByName("minecraft:vault")!);
        player.Inventory.Main[0] = ItemStack.Of("trial_key", 2);
        var vault = world.GetBlock(5, Floor, 8)!;
        Assert.True(server.UnlockVault(player, vault, 5, Floor, 8));
        Assert.False(server.UnlockVault(player, world.GetBlock(5, Floor, 8)!, 5, Floor, 8)); // busy
        var tag = Nbt.ReadAll(Nbt.Write(world.GetBlockEntity(5, Floor, 8)!.NetworkNbt(5, Floor, 8), network: true), network: true)[0];
        Assert.Equal(["display_item", "connected_players", "connected_particle_range"], tag.Keys);
        var shown = Assert.IsType<OrderedDictionary<string, object>>(tag["display_item"]);
        Assert.IsType<byte>(shown["Count"]);
        Assert.IsType<short>(shown["Damage"]);
        Assert.IsType<string>(shown["Name"]);
        Assert.IsType<float>(tag["connected_particle_range"]);
        Assert.IsType<NbtList>(tag["connected_players"]);
        Run(60);
        Assert.Equal("[]", world.GetBlockEntity(5, Floor, 8)!.Data["_loot"]);
        Assert.False(server.UnlockVault(player, vault, 5, Floor, 8)); // once per player
        Assert.Equal("minecraft:heavy_core", Assert.Single(DropRules.Drops(Blocks.ByName("minecraft:heavy_core")!, ItemStack.Of("iron_pickaxe"), Random.Shared)).Type.Name);
    }
}
