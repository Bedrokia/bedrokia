using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit.Abstractions;

namespace Bedrokia.Tests;

/// <summary>What 300 mobs around one player cost a tick (natural spawning off, so the crowd stays the same).</summary>
public class MobTickBenchmarkTests(ITestOutputHelper output)
{
    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    [Fact]
    public async Task Three_hundred_mobs_tick()
    {
        const int floor = 150;
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false,
            SpawnAnimals = false, SpawnMonsters = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var cx = -2; cx <= 2; cx++)
        for (var cz = -2; cz <= 2; cz++)
            await server.World.GetChunkAsync(cx, cz);
        for (var x = -32; x < 48; x++)
        for (var z = -32; z < 48; z++)
        {
            server.World.SetBlock(x, floor - 1, z, Blocks.Stone);
            for (var y = floor; y < floor + 4; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        server.World.Time = 18000;
        server.AddPlayer(new BedrockConnection(server, new FakeTransport(), 100)
        {
            Position = (8f, floor + BedrockConnection.EyeHeight, 8f), IsInGame = true,
        });
        server.Events.PlayerDamage += e => e.Cancelled = true; // the crowd must not kill its target
        MobKind[] kinds = [MobKind.Zombie, MobKind.Skeleton, MobKind.Spider, MobKind.Cow, MobKind.Sheep, MobKind.Wolf, MobKind.Slime,
            MobKind.Enderman, MobKind.IronGolem, MobKind.Pig, MobKind.Chicken, MobKind.Husk];
        var random = new Random(1);
        for (var i = 0; i < 300; i++)
            server.Mobs.Spawn(kinds[i % kinds.Length], random.Next(-30, 46) + 0.5, floor, random.Next(-30, 46) + 0.5);

        for (long t = 1; t <= 100; t++)
            server.Mobs.Tick(t); // warm up
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var ticks = new double[400];
        for (var t = 0; t < ticks.Length; t++)
        {
            var start = Stopwatch.GetTimestamp();
            server.Mobs.Tick(101 + t);
            ticks[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(ticks);
        output.WriteLine($"{server.Mobs.All.Count} mobs: average {ticks.Average():0.00} ms, p95 {ticks[380]:0.00} ms, max {ticks[^1]:0.00} ms, {allocated / 400 / 1024} KB a tick");
        Assert.True(ticks.Average() < 25, "mobs must leave room in the 50 ms tick");
    }
}
