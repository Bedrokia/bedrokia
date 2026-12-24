using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class CopperGolemTests
{
    private const int Floor = 100;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static BedrokiaServer Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0 },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.World.Time = 6000;
        for (var x = -1; x < 17; x++)
        for (var z = -1; z < 17; z++)
        for (var y = Floor - 1; y < Floor + 8; y++)
            server.World.SetBlock(x, y, z, y < Floor || x is -1 or 16 || z is -1 or 16 ? Blocks.ByName("stone")! : Blocks.Air);
        server.AddPlayer(new BedrockConnection(server, new FakeTransport(), 100) { Position = (2f, Floor + BedrockConnection.EyeHeight, 14f), IsInGame = true });
        return server;
    }

    private static Inventory Chest(BedrokiaServer server, string name, int x, int y, int z, string facing = "south")
    {
        var block = Blocks.Get(name, ("minecraft:cardinal_direction", facing));
        server.World.SetBlock(x, y, z, block);
        server.World.SetBlockEntity(x, y, z, BlockEntity.For(block)!);
        return server.World.ContainerItems(x, y, z)!;
    }

    private static int Count(Inventory chest) => chest.Slots.Sum(s => s?.Count ?? 0);

    private static BlockType Block(string name) => Blocks.ByName(name)!;

    [Fact]
    public void A_copper_golem_carries_items_from_a_copper_chest_to_a_wooden_one()
    {
        var server = Arena();
        var from = Chest(server, "copper_chest", 4, Floor, 1);
        var to = Chest(server, "chest", 12, Floor, 1);
        from[0] = ItemStack.Of("cobblestone", 40);
        var golem = server.Mobs.Spawn(MobKind.CopperGolem, 8, Floor, 8, server.World)!;
        var (x, y, z) = (golem.X, golem.Y, golem.Z);
        for (var t = 0; t < 1200; t++)
        {
            server.Mobs.Tick(server.CurrentTick++);
            Assert.True(Math.Abs(golem.X - x) + Math.Abs(golem.Z - z) < 0.3 && Math.Abs(golem.Y - y) < 0.7, $"jumped at tick {t}");
            (x, y, z) = (golem.X, golem.Y, golem.Z);
        }
        Assert.Equal((0, 40), (Count(from), Count(to)));
    }

    [Fact]
    public void A_golem_leaves_a_chest_out_of_reach_for_another_one()
    {
        var server = Arena();
        Chest(server, "copper_chest", 4, Floor, 1)[0] = ItemStack.Of("cobblestone", 16);
        var high = Chest(server, "chest", 5, Floor + 3, 1);
        var low = Chest(server, "chest", 12, Floor, 12, "north");
        server.Mobs.Spawn(MobKind.CopperGolem, 5, Floor, 5, server.World);
        for (var t = 0; t < 500; t++)
            server.Mobs.Tick(server.CurrentTick++);
        Assert.Equal((0, 16), (Count(high), Count(low)));
    }

    [Fact]
    public void A_golem_hit_at_a_chest_takes_its_hands_out()
    {
        var server = Arena();
        Chest(server, "copper_chest", 8, Floor, 6)[0] = ItemStack.Of("cobblestone", 40);
        var golem = server.Mobs.Spawn(MobKind.CopperGolem, 8.5, Floor, 7.5, server.World)!;
        for (var t = 0; t < 200 && golem.ChestUse == 0; t++)
            server.Mobs.Tick(server.CurrentTick++);
        Assert.Equal(1, golem.ChestUse);
        golem.PanicTicks = 40;
        for (var t = 0; t < 4; t++)
            server.Mobs.Tick(server.CurrentTick++);
        Assert.Equal(0, golem.ChestUse);
    }

    [Theory]
    [InlineData("stone", 1)] [InlineData("copper_chest", 0.95)] [InlineData("oak_slab", 0.5)] [InlineData("grass_path", 0.9375)]
    [InlineData("white_carpet", 0.0625)] [InlineData("oak_fence", 1.5)] [InlineData("red_wool_slab", 0.5)] [InlineData("poplar_button", 0)]
    public void Things_rest_on_the_real_top_of_a_block(string name, double top)
    {
        var server = Arena();
        server.World.SetBlock(5, Floor, 5, Block(name));
        Assert.Equal(Floor + top, BlockPhysics.Land(server.World, 5.5, Floor - 0.5, 5.5, Floor + 2, 0.3, 1), 3);
    }

    [Fact]
    public void Mobs_do_not_cross_a_fence_but_pass_an_open_door()
    {
        var server = Arena();
        for (var x = 0; x < 16; x++)
            server.World.SetBlock(x, Floor, 8, Block("oak_fence"));
        var pig = server.Mobs.Spawn(MobKind.Pig, 5.5, Floor, 4.5, server.World)!;
        Assert.True((server.Mobs.FindPath(pig, (5, Floor, 12)) ?? []).All(n => n.Z < 8));
        var door = Blocks.StatesOf("minecraft:wooden_door").First(b => Convert.ToInt32(b.States["open_bit"]) == 1 && Convert.ToInt32(b.States["upper_block_bit"]) == 0);
        server.World.SetBlock(5, Floor, 8, door);
        server.World.SetBlock(5, Floor + 1, 8, door.WithState("upper_block_bit", (byte)1));
        Assert.Contains(server.Mobs.FindPath(pig, (5, Floor, 12))!, n => n.Z > 8);
        server.World.SetBlock(5, Floor, 8, door.WithState("open_bit", (byte)0));
        Assert.True((server.Mobs.FindPath(pig, (5, Floor, 12)) ?? []).All(n => n.Z < 8));
    }

    [Fact]
    public void Every_block_state_has_its_shape()
    {
        foreach (var line in System.Text.Encoding.UTF8.GetString(Items.Resource("block_shapes.tsv")).Split('\n'))
            if (line.Split('\t') is [var name, var ids] && line[0] != '#' && ids.Contains(','))
                Assert.Equal((name, ids.Split(',').Length), (name, Blocks.StatesOf(name).Count()));
    }
}
