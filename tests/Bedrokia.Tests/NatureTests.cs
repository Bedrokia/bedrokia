using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Plants, water, copper, the pale garden and sculk, on a floor high in the sky.</summary>
public class NatureTests
{
    private const int Y = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena(string floor = "grass_block")
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.Config.SpawnProtection = 0;
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            server.World.SetBlock(x, Y - 1, z, Blocks.ByName(floor)!);
            for (var y = Y; y < Y + 40; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (8f, Y + BedrockConnection.EyeHeight, 8f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static void Hold(BedrockConnection player, string item, int count = 10) =>
        player.Inventory.Main[player.Inventory.SelectedSlot] = ItemStack.Of(item, count) ?? throw new ArgumentException(item);

    // What a click does: the block's own use, else the held item on it.
    private static bool Click(BedrokiaServer s, BedrockConnection p, int x, int y, int z, int face = 1)
    {
        object Call(string name, params object[] args) => typeof(BedrockConnection).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(p, args)!;
        var block = s.World.GetBlock(x, y, z)!;
        return (bool)Call("UseBlock", block, x, y, z, face) || p.Inventory.Held is { } held && (bool)Call("UseItemOn", held, block, x, y, z, face);
    }

    private static string At(BedrokiaServer s, int x, int y, int z) => s.World.GetBlock(x, y, z)!.Name["minecraft:".Length..];

    private static int State(BedrokiaServer s, int x, int y, int z, string key) => Convert.ToInt32(s.World.GetBlock(x, y, z)!.States[key]);

    private static void Ticks(BedrokiaServer s, int count)
    {
        for (var i = 0; i < count; i++)
            s.Tick();
    }

    private static int Dropped(BedrokiaServer s, string item) =>
        s.World.DroppedItems!.All.Where(d => d.Stack.Type.Name == "minecraft:" + item).Sum(d => d.Stack.Count);

    // --- Growth ---

    [Fact]
    public void Sweet_berries_are_planted_grow_and_are_picked_by_a_click()
    {
        var (s, p) = Arena();
        Hold(p, "sweet_berries");
        Assert.True(Click(s, p, 5, Y - 1, 5));
        Assert.Equal("sweet_berry_bush", At(s, 5, Y, 5));
        Assert.Equal(9, p.Inventory.Held!.Count);
        for (var i = 0; i < 3; i++)
            Assert.True(s.Grow(5, Y, 5, boneMeal: true));
        Assert.Equal(3, State(s, 5, Y, 5, "growth"));
        Assert.True(Click(s, p, 5, Y, 5));
        Assert.Equal(1, State(s, 5, Y, 5, "growth"));
        Assert.InRange(Dropped(s, "sweet_berries"), 2, 3);
        Assert.False(Click(s, p, 5, Y, 5, face: 2)); // nothing to pick any more, nothing to plant there
    }

    [Fact]
    public void Planting_asks_the_plugins_first()
    {
        var (s, p) = Arena();
        s.Events.BlockPlace += e => e.Cancel();
        Hold(p, "bamboo");
        Click(s, p, 5, Y - 1, 5);
        Assert.Equal("air", At(s, 5, Y, 5));
        Assert.Equal(10, p.Inventory.Held!.Count);
    }

    [Theory]
    [InlineData(2, 0, -1, 0)] // clicked from the north: the log is to the south of the pod
    [InlineData(3, 0, 1, 2)]
    [InlineData(4, -1, 0, 3)]
    [InlineData(5, 1, 0, 1)]
    public void Cocoa_faces_its_jungle_log(int face, int dx, int dz, int direction)
    {
        var (s, p) = Arena();
        s.World.SetBlock(5, Y, 5, Blocks.Get("jungle_log", ("pillar_axis", "y")));
        Hold(p, "cocoa_beans");
        Assert.True(Click(s, p, 5, Y, 5, face));
        Assert.Equal(direction, State(s, 5 + dx, Y, 5 + dz, "direction"));
        Assert.True(s.Grow(5 + dx, Y, 5 + dz, boneMeal: true));
        Assert.Equal(1, State(s, 5 + dx, Y, 5 + dz, "age"));
        // Not on another wood: refused, not placed as a plain block.
        s.World.SetBlock(9, Y, 9, Blocks.Get("oak_log", ("pillar_axis", "y")));
        Assert.True(Click(s, p, 9, Y, 9, face));
        Assert.Equal("air", At(s, 9 + dx, Y, 9 + dz));
        Assert.Equal(9, p.Inventory.Held!.Count);
    }

    [Fact]
    public void Bamboo_grows_to_its_height_with_its_leaves_on_top()
    {
        var (s, p) = Arena();
        Hold(p, "bamboo");
        Click(s, p, 5, Y - 1, 5);
        Assert.Equal("bamboo_sapling", At(s, 5, Y, 5));
        for (var i = 0; i < 40; i++)
            s.Grow(5, Y, 5, boneMeal: true);
        var height = 0;
        while (At(s, 5, Y + height, 5) == "bamboo")
            height++;
        Assert.Equal(BedrokiaServer.BambooHeight(5, 5), height);
        Assert.InRange(height, 12, 16);
        Assert.Equal("large_leaves", s.World.GetBlock(5, Y + height - 1, 5)!.States["bamboo_leaf_size"]);
        Assert.Equal("small_leaves", s.World.GetBlock(5, Y + height - 3, 5)!.States["bamboo_leaf_size"]);
        Assert.Equal("no_leaves", s.World.GetBlock(5, Y + height - 4, 5)!.States["bamboo_leaf_size"]);
    }

    [Fact]
    public void Kelp_grows_in_water_and_leaves_it_behind()
    {
        var (s, p) = Arena();
        for (var x = 4; x <= 6; x++)
        for (var z = 4; z <= 6; z++)
        for (var y = Y; y < Y + 4; y++)
            s.World.SetBlock(x, y, z, x == 5 && z == 5 ? Fluids.Source("water") : Blocks.Stone);
        Hold(p, "kelp");
        Click(s, p, 5, Y - 1, 5);
        Assert.Equal("kelp", At(s, 5, Y, 5));
        Assert.True(s.World.IsWaterlogged(5, Y, 5));
        s.World.SetBlock(5, Y, 5, Blocks.Get("kelp", ("kelp_age", 3)));
        Assert.True(s.Grow(5, Y, 5, boneMeal: true));
        Assert.Equal(4, State(s, 5, Y + 1, 5, "kelp_age"));
        Assert.True(s.World.IsWaterlogged(5, Y + 1, 5));
        s.SetBlockAndUpdate(5, Y + 1, 5, Blocks.Air);
        Ticks(s, 3);
        Assert.True(Fluids.IsSource(s.World.GetBlock(5, Y + 1, 5)));
    }

    [Fact]
    public void Cave_vines_hang_grow_and_give_their_berries()
    {
        var (s, p) = Arena();
        s.World.SetBlock(5, Y + 3, 5, Blocks.Stone);
        Hold(p, "glow_berries");
        Assert.True(Click(s, p, 5, Y + 3, 5, face: 0));
        Assert.Equal("cave_vines", At(s, 5, Y + 2, 5));
        Assert.True(s.Grow(5, Y + 2, 5, boneMeal: true));
        Assert.Equal("cave_vines_head_with_berries", At(s, 5, Y + 2, 5));
        s.World.SetBlock(5, Y + 2, 5, BedrokiaServer.CaveVine(true, true, 0));
        for (var i = 0; i < 1000 && At(s, 5, Y + 1, 5) == "air"; i++)
            s.Grow(5, Y + 2, 5, boneMeal: false);
        Assert.Equal("cave_vines_body_with_berries", At(s, 5, Y + 2, 5)); // no longer the lowest one
        Assert.True(Click(s, p, 5, Y + 2, 5));
        Assert.Equal("cave_vines", At(s, 5, Y + 2, 5));
        Assert.Equal(1, Dropped(s, "glow_berries"));
    }

    [Fact]
    public void Torchflowers_and_pitchers_reach_their_last_stage()
    {
        var (s, p) = Arena("farmland");
        Hold(p, "torchflower_seeds");
        Click(s, p, 5, Y - 1, 5);
        s.Grow(5, Y, 5, boneMeal: true);
        Assert.Equal("torchflower_crop", At(s, 5, Y, 5));
        s.Grow(5, Y, 5, boneMeal: true);
        Assert.Equal("torchflower", At(s, 5, Y, 5));

        Hold(p, "pitcher_pod");
        Click(s, p, 7, Y - 1, 5);
        for (var i = 0; i < 4; i++)
            Assert.True(s.Grow(7, Y, 5, boneMeal: true));
        Assert.False(s.Grow(7, Y, 5, boneMeal: true));
        Assert.Equal((7, 0), (State(s, 7, Y, 5, "growth"), State(s, 7, Y, 5, "upper_block_bit")));
        Assert.Equal((7, 1), (State(s, 7, Y + 1, 5, "growth"), State(s, 7, Y + 1, 5, "upper_block_bit")));
    }

    [Fact]
    public void Vines_twisting_vines_chorus_and_amethyst_grow_by_themselves()
    {
        var (s, _) = Arena();
        s.World.SetBlock(5, Y, 5, Blocks.ByName("budding_amethyst")!);
        for (var i = 0; i < 600; i++)
            s.Grow(5, Y, 5, boneMeal: false);
        Assert.Equal("amethyst_cluster", At(s, 5, Y + 1, 5));
        Assert.Equal("up", s.World.GetBlock(5, Y + 1, 5)!.States["minecraft:block_face"]);

        s.World.SetBlock(2, Y, 2, Blocks.Get("twisting_vines", ("twisting_vines_age", 20)));
        for (var y = Y; y < Y + 8; y++)
            for (var i = 0; i < 300; i++)
                s.Grow(2, y, 2, boneMeal: false);
        Assert.Equal(25, State(s, 2, Y + 5, 2, "twisting_vines_age"));
        Assert.Equal("air", At(s, 2, Y + 6, 2));

        for (var y = Y; y < Y + 5; y++)
            s.World.SetBlock(8, y, 5, Blocks.Stone);
        s.World.SetBlock(8, Y + 4, 6, Blocks.Get("vine", ("vine_direction_bits", 4))); // on the stone to its north
        for (var i = 0; i < 200; i++)
            s.Grow(8, Y + 4, 6, boneMeal: false);
        Assert.Equal("vine", At(s, 8, Y + 3, 6));

        s.World.SetBlock(12, Y - 1, 12, Blocks.ByName("end_stone")!);
        s.World.SetBlock(12, Y, 12, Blocks.Get("chorus_flower", ("age", 0)));
        for (var i = 0; i < 40; i++)
            for (var x = 0; x < 16; x++)
            for (var z = 8; z < 16; z++)
            for (var y = Y; y < Y + 24; y++)
                if (At(s, x, y, z) == "chorus_flower")
                    s.Grow(x, y, z, boneMeal: false);
        Assert.Equal("chorus_plant", At(s, 12, Y, 12));
    }

    [Theory]
    [InlineData("oak_sapling", "oak_log", "oak_leaves", false)]
    [InlineData("birch_sapling", "birch_log", "birch_leaves", false)]
    [InlineData("spruce_sapling", "spruce_log", "spruce_leaves", false)]
    [InlineData("spruce_sapling", "spruce_log", "spruce_leaves", true)]
    [InlineData("jungle_sapling", "jungle_log", "jungle_leaves", false)]
    [InlineData("jungle_sapling", "jungle_log", "jungle_leaves", true)]
    [InlineData("acacia_sapling", "acacia_log", "acacia_leaves", false)]
    [InlineData("dark_oak_sapling", "dark_oak_log", "dark_oak_leaves", true)]
    [InlineData("pale_oak_sapling", "pale_oak_log", "pale_oak_leaves", true)]
    [InlineData("cherry_sapling", "cherry_log", "cherry_leaves", false)]
    [InlineData("poplar_sapling", "poplar_log", "poplar_leaves", false)]
    [InlineData("mangrove_propagule", "mangrove_log", "mangrove_leaves", false)]
    [InlineData("azalea", "oak_log", "azalea_leaves", false)]
    public void Each_sapling_grows_its_own_tree(string sapling, string log, string leaves, bool four)
    {
        var (s, _) = Arena();
        foreach (var (x, z) in four ? new[] { (7, 7), (8, 7), (7, 8), (8, 8) } : [(7, 7)])
            s.World.SetBlock(x, Y, z, Blocks.ByName(sapling)!);
        for (var i = 0; i < 200 && At(s, 7, Y, 7) == sapling; i++)
            s.Grow(7, Y, 7, boneMeal: true);
        var names = new Dictionary<string, int>();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        for (var y = Y; y < Y + 40; y++)
            names[At(s, x, y, z)] = names.GetValueOrDefault(At(s, x, y, z)) + 1;
        Assert.True(names.GetValueOrDefault(log) >= 4, string.Join(' ', names));
        Assert.True(names.Where(n => n.Key.Contains(leaves)).Sum(n => n.Value) >= 15, string.Join(' ', names));
        Assert.DoesNotContain(names.Keys, n => n.EndsWith("_log") && n != log);
        Assert.DoesNotContain(names.Keys, n => n == sapling && sapling != "mangrove_propagule");
    }

    [Fact]
    public void A_lone_dark_oak_sapling_stays_a_sapling()
    {
        var (s, _) = Arena();
        s.World.SetBlock(7, Y, 7, Blocks.ByName("dark_oak_sapling")!);
        for (var i = 0; i < 100; i++)
            s.Grow(7, Y, 7, boneMeal: true);
        Assert.Equal("dark_oak_sapling", At(s, 7, Y, 7));
    }

    [Theory]
    [InlineData("moss_block")]
    [InlineData("pale_moss_block")]
    public void Bone_meal_spreads_moss(string moss)
    {
        var (s, _) = Arena();
        s.World.SetBlock(7, Y - 1, 7, Blocks.ByName(moss)!);
        Assert.True(s.Grow(7, Y - 1, 7, boneMeal: true));
        Assert.Equal(moss, At(s, 8, Y - 1, 8));
        Assert.Equal("grass_block", At(s, 12, Y - 1, 12));
    }
}
