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
}
