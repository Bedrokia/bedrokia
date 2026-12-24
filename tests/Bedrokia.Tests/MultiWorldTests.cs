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

using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

public sealed class MultiWorldTests
{
    private sealed class FakeTransport : IGameTransport
    {
        public System.Net.IPEndPoint RemoteEndPoint { get; } = new(System.Net.IPAddress.Loopback, 19132);
        public System.Security.Cryptography.ECDsa? PeerPublicKey => null;
        public List<byte[]> Batches { get; } = [];
        public void Send(byte[] batch) => Batches.Add(batch);
        public void Disconnect(string reason) { }
    }

    private static BedrokiaServer NewServer()
    {
        var folder = TestWorlds.NewDirectory();
        foreach (var name in new[] { "world", "arena" })
        {
            new WorldSettings { Generator = "flat" }.Save(Path.Combine(folder, name));
            World.OpenOrCreate(Path.Combine(folder, name), 1);
        }
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = folder, Port = 0, OnlineMode = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        return server;
    }

    private static BedrockConnection Join(BedrokiaServer server, FakeTransport? client = null, long id = 100)
    {
        var player = new BedrockConnection(server, client ?? new(), id) { Position = (8.5f, 100, 8.5f), IsInGame = true };
        player.Info = new PlayerInfo(Guid.NewGuid(), id, "player" + id, "", 1, new byte[64]);
        server.AddPlayer(player);
        return player;
    }

    [Fact]
    public void Only_existing_worlds_of_the_worlds_folder_open_and_once()
    {
        var server = NewServer();
        foreach (var name in new[] { "", ".", "..", "../x", "a\\b", "C:x", "a\0" })
            Assert.Throws<ArgumentException>(() => server.LoadWorld(name));
        Assert.Throws<DirectoryNotFoundException>(() => server.LoadWorld("missing"));
        Assert.False(Directory.Exists(Path.Combine(server.Config.WorldsDirectory, "missing")));

        var arena = server.LoadWorld("arena");
        Assert.Same(arena, server.LoadWorld("arena"));
        Assert.Same(arena, server.WorldByName("arena"));
        Assert.Same(server.World, server.LoadWorld("world"));
        Assert.Equal([server.World, arena], server.Worlds);
        Assert.False(server.UnloadWorld(server.World));
    }

    [Fact]
    public async Task A_closed_world_keeps_its_blocks_and_animals_and_leaves_nothing_behind()
    {
        var server = NewServer();
        var arena = server.LoadWorld("arena");
        await arena.GetChunkAsync(0, 0);
        await server.World.GetChunkAsync(0, 0);
        arena.SetBlock(1, 50, 1, Blocks.ByName("gold_block")!);
        Assert.NotNull(server.Mobs.Spawn(MobKind.Cow, 4, 60, 4, arena));
        Assert.NotNull(server.Mobs.Spawn(MobKind.Pig, 4, 60, 4, server.World));
        server.Mobs.All[0].Persistent = server.Mobs.All[1].Persistent = true;
        server.PrimeTnt(3, 60, 3, world: arena);
        Assert.NotNull(server.Vehicles.Place("oak_boat", arena, 6, 60, 6, 0));

        Assert.True(server.UnloadWorld(arena));
        Assert.False(server.UnloadWorld(arena));
        Assert.Equal([server.World], server.Worlds);
        Assert.Equal(MobKind.Pig, Assert.Single(server.Mobs.All).Kind); // the main world is left alone
        Assert.Empty(server.Vehicles.All);
        Assert.Equal(0, server.PrimedTntCount);
        server.Tick();

        // Its folder is free: it can be renamed, then opened again under its new name.
        Directory.Move(arena.Folder, arena.Folder + "2");
        var again = server.LoadWorld("arena2");
        Assert.NotSame(arena, again);
        Assert.Equal("minecraft:gold_block", (await again.GetChunkAsync(0, 0)).GetBlock(1, 50, 1).Name);
        Assert.Single(server.Vehicles.All);
        for (var i = 0; i < 40; i++)
            server.Tick();
        Assert.Contains(server.Mobs.All, m => m.Kind == MobKind.Cow && m.World == again);
    }

    [Fact]
    public async Task A_player_changes_world_without_a_dimension_change_and_is_sent_back_when_it_closes()
    {
        var server = NewServer();
        var arena = server.LoadWorld("arena");
        await arena.GetChunkAsync(0, 0);
        var client = new FakeTransport();
        var player = Join(server, client);
        List<uint> Sent()
        {
            var ids = client.Batches.SelectMany(b => player.Codec.Decode(b)).Select(p => new BedrockReader(p).VarUInt32() & 0x3FF).ToList();
            client.Batches.Clear();
            return ids;
        }

        player.ChangeDimension(arena, 1.5f, 60, 1.5f);
        Assert.Same(arena, player.World);
        var packets = Sent();
        Assert.DoesNotContain(61u, packets); // the client ignores a change to the dimension it is in
        Assert.Contains(19u, packets);
        Assert.Contains(10u, packets);
        Assert.Equal("arena", player.Snapshot().World);

        Assert.True(server.UnloadWorld(arena));
        Assert.Same(server.World, player.World);
        Assert.Equal(server.World.Spawn.X + 0.5f, player.Position.X);
        Assert.Equal("world", player.Snapshot().World);

        new WorldSettings { Generator = "nether" }.Save(Path.Combine(server.Config.WorldsDirectory, "hell"));
        World.OpenOrCreate(Path.Combine(server.Config.WorldsDirectory, "hell"), 1);
        Sent();
        player.ChangeDimension(server.LoadWorld("hell"), 1.5f, 60, 1.5f);
        Assert.Contains(61u, Sent());
    }

    [Fact]
    public void A_saved_position_is_only_used_in_its_own_world()
    {
        var server = NewServer();
        PlayerData In(string? world) => new(500, 70, 500, GameMode.Survival, 0, [], [], [], World: world);
        Assert.Same(server.World, server.WorldOf(In(null))); // file of an older version
        Assert.Same(server.World, server.WorldOf(In("world")));
        Assert.Null(server.WorldOf(In("arena"))); // closed: the spawn of the main world
        var arena = server.LoadWorld("arena");
        Assert.Same(arena, server.WorldOf(In("arena")));
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<PlayerData>("""{"X":1,"Y":2,"Z":3,"GameMode":0,"SelectedSlot":0,"Main":[],"Armour":[],"Offhand":[]}""")!.World);
    }

    [Fact]
    public void Each_world_has_its_own_time()
    {
        var server = NewServer();
        var arena = server.LoadWorld("arena");
        (server.World.Time, arena.Time) = (100, 5000);
        arena.Settings.DaylightCycle = false;
        server.Tick();
        Assert.Equal((101, 5000), (server.World.Time, arena.Time));
        arena.Settings.DaylightCycle = true;
        server.Tick();
        Assert.Equal((102, 5001), (server.World.Time, arena.Time));
    }

    [Fact]
    public async Task A_bed_brings_back_to_its_own_world_and_to_the_main_spawn_once_it_is_closed()
    {
        var server = NewServer();
        var arena = server.LoadWorld("arena");
        await arena.GetChunkAsync(0, 0);
        var player = Join(server);
        player.ChangeDimension(arena, 1.5f, 60, 1.5f);
        arena.SetBlock(2, 60, 2, Blocks.ByName("bed")!);
        typeof(BedrockConnection).GetMethod("UseBed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(player, [arena.GetBlock(2, 60, 2)!, 2, 60, 2, true]);

        Die(player);
        Assert.Same(arena, player.World);
        Assert.Equal((2.5f, 2.5f), (player.Position.X, player.Position.Z));

        Assert.True(server.UnloadWorld(arena));
        Die(player);
        Assert.Same(server.World, player.World);
        Assert.Equal(server.World.Spawn.X + 0.5f, player.Position.X);
    }

    private static void Die(BedrockConnection player)
    {
        for (var i = 0; i < 20; i++)
            player.TickHealth(); // no longer safe from the blow before
        player.Damage(1000, 0, 0, armour: false);
        Assert.True(player.Dead);
        var respawn = new BedrockReader(new BedrockWriter().Vec3(0, 0, 0).Byte(2).VarUInt64((ulong)player.EntityId).ToArray());
        player.OnRespawnRequest(ref respawn);
        Assert.False(player.Dead);
    }
}
