using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Brittle ice, potent sulfur geysers, the playlist of a jukebox and the trumpets of note blocks.</summary>
public class IceGeyserPlaylistTests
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
        for (var y = Floor - 3; y < Floor + 24; y++)
            server.World.SetBlock(x, y, z, y < Floor ? Blocks.Stone : Blocks.Air);
        var player = new BedrockConnection(server, new FakeTransport(), 100) { IsInGame = true };
        server.AddPlayer(player);
        Stand(player, 1, Floor, 1);
        return (server, player);
    }

    private static void Stand(BedrockConnection player, int x, double feet, int z) =>
        player.Position = (x + 0.5f, (float)feet + BedrockConnection.EyeHeight, z + 0.5f);

    private static void Ticks(BedrokiaServer server, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            server.CurrentTick++;
            server.TickBlocks();
        }
    }

    private static int? Age(BedrokiaServer server, int x) =>
        server.World.GetBlock(x, Floor, 5) is { Name: "minecraft:brittle_ice" } ice ? Convert.ToInt32(ice.States["age"]) : null;

    [Fact]
    public void Brittle_ice_cracks_under_a_player_and_breaks()
    {
        var (server, player) = Arena();
        foreach (var x in new[] { 5, 6 })
            server.World.SetBlock(x, Floor, 5, Blocks.Get("brittle_ice", ("age", 0)));
        server.World.SetBlock(5, Floor + 1, 5, Blocks.ByName("white_carpet")!);
        Stand(player, 5, Floor + 1.0625, 5);
        Ticks(server, 4);
        Assert.Equal(1, Age(server, 5)); // at once, through the carpet
        Stand(player, 1, Floor, 1);
        Ticks(server, 60);
        Assert.Equal(1, Age(server, 5)); // kept
        Stand(player, 5, Floor + 1.0625, 5);
        Ticks(server, 80);
        Assert.True(server.World.GetBlock(5, Floor, 5)!.IsAir);
        Assert.Equal(1, Age(server, 6)); // its neighbour
    }

    [Fact]
    public void Strays_and_spectators_do_not_crack_it_but_zombies_do()
    {
        var (server, player) = Arena();
        server.World.SetBlock(5, Floor, 5, Blocks.Get("brittle_ice", ("age", 0)));
        player.SetGameMode(GameMode.Spectator);
        Stand(player, 5, Floor + 1, 5);
        server.Mobs.Spawn(MobKind.Stray, 5.5, Floor + 1, 5.5, server.World)!.OnGround = true;
        Ticks(server, 30);
        Assert.Equal(0, Age(server, 5));
        server.Mobs.Spawn(MobKind.Zombie, 5.5, Floor + 1, 5.5, server.World)!.OnGround = true;
        Ticks(server, 4);
        Assert.Equal(1, Age(server, 5));
    }

    [Fact]
    public void Water_beside_blue_ice_becomes_brittle_ice()
    {
        var (server, _) = Arena();
        server.World.SetBlock(4, Floor, 5, Blocks.ByName("blue_ice")!);
        server.SetBlockAndUpdate(5, Floor, 5, Fluids.Source("water"));
        Ticks(server, 10);
        Assert.Equal(0, Age(server, 5));
    }

    [Theory]
    [InlineData(5)] [InlineData(10)] [InlineData(20)]
    public void A_launch_reaches_its_height(int height)
    {
        double risen = 0;
        for (var speed = BedrokiaServer.LaunchSpeed(height); speed > 0; speed = (speed - 0.08) * 0.98)
            risen += speed;
        Assert.InRange(risen, height, height + 2.5);
    }

    [Fact]
    public void A_geyser_pushes_mobs_up_to_a_block_in_the_way()
    {
        var (server, _) = Arena();
        server.World.SetBlock(5, Floor - 3, 5, Fluids.Source("lava"));
        server.World.SetBlock(5, Floor - 1, 5, Fluids.Source("water"));
        server.SetBlockAndUpdate(5, Floor - 2, 5, Blocks.ByName("potent_sulfur")!);
        var inside = server.Mobs.Spawn(MobKind.Pig, 5.5, Floor + 0.5, 5.5, server.World)!;
        var outside = server.Mobs.Spawn(MobKind.Pig, 7.5, Floor, 5.5, server.World)!;
        Ticks(server, 24);
        Assert.Equal("continuous", server.World.GetBlock(5, Floor - 2, 5)!.States["potent_sulfur_state"]);
        Assert.InRange(inside.Vy, 0.7, 1.2);
        Assert.Equal(0, outside.Vy);
        inside.Vy = 0;
        server.World.SetBlock(5, Floor, 5, Blocks.Stone);
        Ticks(server, 4);
        Assert.Equal(0, inside.Vy);
    }

    [Fact]
    public void A_chest_above_a_jukebox_is_its_playlist()
    {
        var (server, _) = Arena();
        var world = server.World;
        server.SetBlockAndUpdate(5, Floor, 5, Blocks.ByName("jukebox")!);
        server.SetBlockAndUpdate(5, Floor + 1, 5, Blocks.ByName("chest")!);
        var chest = BedrokiaServer.MachineAt(world, 5, Floor + 1, 5)!.Items!;
        string? Playing() => ItemNbt.Read(world.GetBlockEntity(5, Floor, 5)?.Data.GetValueOrDefault("RecordItem"))?.Type.Name["minecraft:music_disc_".Length..];
        void Expect(string playing, params int[] filled)
        {
            Assert.Equal(playing, Playing());
            Assert.Equal(filled, Enumerable.Range(0, 27).Where(i => chest[i] is not null));
        }
        chest[0] = ItemStack.Of("stone");
        chest[2] = ItemStack.Of("music_disc_11"); // 71 s
        chest[7] = ItemStack.Of("music_disc_mellohi"); // 96 s
        server.ContainerChanged(world, 5, Floor + 1, 5);
        Ticks(server, 2);
        Expect("11", 0, 7);
        Ticks(server, 71 * 20);
        Expect("mellohi", 0, 2);
        Ticks(server, 96 * 20);
        Expect("11", 0, 7);
        Assert.NotNull(server.TakeRecord(world, 5, Floor, 5)); // by hand: the next one, which is then alone and loops
        Ticks(server, 2);
        Expect("mellohi", 0);
        Ticks(server, 96 * 20 + 2);
        Expect("mellohi", 0);
        // No room for the disc that ends: it stays where it is.
        for (var i = 1; i < 27; i++)
            chest[i] = ItemStack.Of(i == 3 ? "music_disc_11" : "stone");
        Ticks(server, 96 * 20 + 2);
        Assert.Equal("mellohi", Playing());
        Assert.Equal("minecraft:music_disc_11", chest[3]!.Type.Name);
        chest[9] = null;
        server.ContainerChanged(world, 5, Floor + 1, 5);
        Ticks(server, 2);
        Assert.Equal("11", Playing());
        Assert.Equal("minecraft:music_disc_mellohi", chest[9]!.Type.Name);
        Assert.Null(chest[3]);
    }

    [Theory]
    [InlineData("copper_block", "note.trumpet")] [InlineData("waxed_copper", "note.trumpet")] [InlineData("exposed_cut_copper", "note.trumpet_exposed")]
    [InlineData("waxed_weathered_cut_copper_stairs", "note.trumpet_weathered")] [InlineData("oxidized_chiseled_copper", "note.trumpet_oxidized")]
    [InlineData("oxidized_cut_copper_slab", "note.trumpet_oxidized")] [InlineData("weathered_double_cut_copper_slab", "note.trumpet_weathered")]
    [InlineData("copper_bulb", null)] [InlineData("copper_grate", null)] [InlineData("copper_trapdoor", null)] [InlineData("stone", null)]
    public void Note_blocks_on_copper_play_the_trumpet(string below, string? sound) => Assert.Equal(sound, BedrokiaServer.Trumpet(Blocks.ByName(below)));
}
