using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Natural spawning in a generated world: right place, right time, bounded numbers.</summary>
public class MobSpawnTests
{
    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    [Theory]
    [InlineData(6000, Difficulty.Normal)]
    [InlineData(18000, Difficulty.Normal)]
    [InlineData(18000, Difficulty.Peaceful)]
    public async Task Mobs_spawn_where_and_when_vanilla_allows(long time, Difficulty difficulty)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, Seed = 42,
            Difficulty = difficulty }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        var world = server.World;
        for (var cx = -3; cx <= 3; cx++)
        for (var cz = -3; cz <= 3; cz++)
            await world.GetChunkAsync(cx, cz);
        world.Time = time;
        var top = Chunk.MaxY - 1;
        while (!BlockPhysics.IsSolid(world.GetBlock(8, top, 8)) && !Fluids.IsLiquid(world.GetBlock(8, top, 8)!))
            top--;
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, top + 1 + BedrockConnection.EyeHeight, 8f), IsInGame = true };
        server.AddPlayer(player);
        server.Mobs.Tick(1); // fills the list of players
        for (var i = 0; i < 6000; i++)
            server.Mobs.TrySpawnNaturally(world, player);

        var mobs = server.Mobs.All;
        if (difficulty != Difficulty.Peaceful) // a peaceful night leaves only fish, where there is water
            Assert.NotEmpty(mobs);
        var natural = MobManager.Rules.Select(r => r.Kind).Append(MobKind.ZombieVillager).ToHashSet();
        Assert.All(mobs, m =>
        {
            Assert.Contains(m.Kind, natural);
            var away = Math.Sqrt(Math.Pow(m.X - 8, 2) + Math.Pow(m.Y - player.Position.Y, 2) + Math.Pow(m.Z - 8, 2));
            Assert.InRange(away, 8, 52); // the herd spreads 2 blocks around a spot 12 (fish) or 24 to 44 blocks away
            Assert.False(m.Persistent);
        });
        Assert.True(mobs.Count(m => m.Kind.Hostile && !m.Cave) <= 8 + 4);
        Assert.True(mobs.Count(m => m.Kind.Hostile && m.Cave) <= 16 + 4);
        if (difficulty == Difficulty.Peaceful)
            Assert.DoesNotContain(mobs, m => m.Kind.Hostile);
        else
            Assert.Contains(mobs, m => m.Kind.Hostile);
        if (time == 6000)
            Assert.DoesNotContain(mobs, m => m.Kind.Hostile && !m.Cave && m.Kind != MobKind.Drowned);
    }

    [Fact]
    public void Every_biome_has_the_mobs_of_vanilla()
    {
        MobKind[] Of(string name) => MobManager.RulesOf(VanillaBiomes.ById.Values.First(b => b.Name == name)).Select(r => r.Kind).ToArray();
        Assert.Contains(MobKind.Husk, Of("desert"));
        Assert.Contains(MobKind.Stray, Of("ice_plains"));
        Assert.Contains(MobKind.Bogged, Of("swampland"));
        Assert.Contains(MobKind.Drowned, Of("river"));
        Assert.Contains(MobKind.Strider, Of("hell"));
        Assert.Contains(MobKind.Hoglin, Of("crimson_forest"));
        Assert.DoesNotContain(Of("mushroom_island"), k => k.Hostile);
        Assert.DoesNotContain(MobKind.Zombie, Of("hell"));
        // Structures and events only: never at random.
        Assert.DoesNotContain(MobManager.Rules, r => r.Kind == MobKind.Guardian || r.Kind == MobKind.Blaze || r.Kind == MobKind.Warden
            || r.Kind == MobKind.WitherSkeleton || r.Kind == MobKind.Shulker || r.Kind == MobKind.Pillager || r.Kind == MobKind.Villager);
        // Every rule fits at least one biome (a mistyped tag would make it silent).
        Assert.All(MobManager.Rules, r => Assert.Contains(VanillaBiomes.ById.Values, b => r.Biome(b)));
    }
}
