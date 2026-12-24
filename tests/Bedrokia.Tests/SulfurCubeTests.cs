using System.Net;
using System.Security.Cryptography;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;
using Xunit;

namespace Bedrokia.Tests;

public class SulfurCubeTests
{
    private const int Floor = 100;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static (BedrokiaServer Server, BedrockConnection Player) Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false, SpawnProtection = 0,
            SpawnAnimals = false, SpawnMonsters = false }, // else a monster of the caves below is counted with the cubes
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        server.World.Time = 6000;
        for (var x = -1; x < 17; x++)
        for (var z = -1; z < 17; z++)
        for (var y = Floor - 1; y < Floor + 8; y++)
            server.World.SetBlock(x, y, z, y < Floor || x is -1 or 16 || z is -1 or 16 ? Blocks.ByName("stone")! : Blocks.Air);
        var player = new BedrockConnection(server, new FakeTransport(), 100) { Position = (2f, Floor + BedrockConnection.EyeHeight, 14f), IsInGame = true };
        server.AddPlayer(player);
        return (server, player);
    }

    private static Mob Cube(BedrokiaServer server, string? block, double x = 8.5, double z = 8.5)
    {
        var cube = server.Mobs.Spawn(MobKind.SulfurCube, x, Floor, z, server.World)!;
        cube.Carried = block is null ? null : ItemStack.Of(block);
        return cube;
    }

    private static void Tick(BedrokiaServer server, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            server.Mobs.Tick(server.CurrentTick++);
    }

    [Theory]
    [InlineData("oak_planks")]
    [InlineData("dirt")]
    [InlineData("stone")]
    [InlineData("iron_block")]
    [InlineData("hay_block")]
    [InlineData("white_wool")]
    [InlineData("packed_ice")]
    [InlineData("mycelium")]
    [InlineData("honeycomb_block")]
    [InlineData("soul_sand")]
    [InlineData("tnt")]
    [InlineData("magma")]
    [InlineData("blue_ice")]
    public void A_cube_with_a_block_is_launched_unhurt_and_comes_to_rest(string block)
    {
        var (server, _) = Arena();
        for (var z = 0; z < 16; z++) // inside the only loaded chunk
        for (var y = Floor; y < Floor + 7; y++)
        {
            server.World.SetBlock(0, y, z, Blocks.ByName("stone")!);
            server.World.SetBlock(15, y, z, Blocks.ByName("stone")!);
        }
        var cube = Cube(server, block);
        Assert.True(cube.Archetype > 0);
        Tick(server, 5);
        Assert.True(server.Mobs.Damage(cube, 5, (6, 8.5)));
        cube.Vy += 0.6; // and it falls from high enough to bounce
        Tick(server, 1200);
        Assert.Equal(8, cube.Health);
        Assert.True(cube.X > 8.6 || cube.X < 8.4, $"did not move: {cube.X}");
        Assert.InRange(cube.X, 1.47, 14.53); // not through the wall
        Assert.Equal((0, 0, 0, true), (cube.Vx, cube.Vy, cube.Vz, cube.OnGround));
        Assert.Equal(Floor, cube.Y, 3);
    }

    [Fact]
    public void Blocks_go_in_out_and_are_picked_up_and_a_player_pushes_the_cube()
    {
        var (server, player) = Arena();
        var cube = Cube(server, null, 4.5, 13.5);
        player.Inventory.Main[0] = ItemStack.Of("dirt", 2);
        Assert.True(server.Mobs.Interact(player, cube));
        player.Inventory.Main[0] = ItemStack.Of("blue_ice", 2);
        Assert.True(server.Mobs.Interact(player, cube)); // exchanged
        Assert.Equal("minecraft:blue_ice", cube.Carried!.Type.Name);
        Assert.Equal("minecraft:dirt", Assert.Single(server.World.DroppedItems!.All).Stack.Type.Name);

        cube.Carried = ItemStack.Of("oak_planks");
        player.Position = ((float)cube.X - 0.7f, Floor + BedrockConnection.EyeHeight, (float)cube.Z);
        var x = cube.X;
        Tick(server, 40);
        Assert.True(cube.X > x + 0.1);

        var free = Cube(server, null, 12.5, 4.5);
        server.DropItem(ItemStack.Of("magma")!, 12.5f, Floor, 4.5f, (0, 0, 0));
        for (var i = 0; i < 40 && free.Carried is null; i++)
            Tick(server, 1);
        Assert.Equal("minecraft:magma", free.Carried?.Type.Name);
    }

    [Fact]
    public void A_tnt_cube_explodes_without_splitting_and_a_dead_free_one_splits()
    {
        var (server, player) = Arena();
        var cube = Cube(server, "tnt", 4.5, 12.5);
        player.Inventory.Main[0] = ItemStack.Of("flint_and_steel");
        Assert.True(server.Mobs.Interact(player, cube));
        Assert.NotEqual(0, cube.Flags & EntityPackets.FlagIgnited);
        Tick(server, 100);
        Assert.Contains(cube, server.Mobs.All);
        Tick(server, 25);
        Assert.Empty(server.Mobs.All);

        var chained = Cube(server, "tnt");
        server.Mobs.Damage(chained, 5, (6, 8.5), source: Bedrokia.Server.Events.DamageSource.Explosion());
        Assert.InRange(chained.FuseTicks, 15, 60);
        server.Mobs.Remove(chained);

        server.Mobs.Damage(Cube(server, null), 100, null);
        var small = server.Mobs.All.Where(m => !m.Dead).ToList();
        Assert.Equal(2, small.Count);
        Assert.All(small, s => Assert.Equal((true, 4f, 0.49f), (s.Baby, s.Health, s.Width)));
        server.Mobs.Damage(small[0], 100, null);
        Assert.Equal(1, server.Mobs.All.Count(m => !m.Dead));
    }

    [Fact]
    public void It_floats_with_planks_and_freezes_water_with_blue_ice()
    {
        var (server, _) = Arena();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        for (var y = Floor - 1; y < Floor + 2; y++)
            server.World.SetBlock(x, y, z, x < 8 ? Fluids.Source("water") : y < Floor ? Blocks.ByName("stone")! : Blocks.Air);
        for (var z = 0; z < 16; z++)
        for (var y = Floor - 1; y < Floor + 2; y++)
            server.World.SetBlock(8, y, z, Blocks.ByName("stone")!);
        var planks = Cube(server, "oak_planks", 4.5, 4.5);
        Tick(server, 200);
        Assert.InRange(planks.Y, Floor + 1.2, Floor + 1.4);
        Assert.Equal(0, planks.Vy);
        var ice = Cube(server, "blue_ice", 8.5, 8.5);
        ice.Y = Floor + 2;
        Tick(server, 5);
        Assert.Equal("minecraft:frosted_ice", server.World.GetBlock(6, Floor + 1, 8)!.Name);
        Assert.Equal("minecraft:water", server.World.GetBlock(4, Floor + 1, 8)!.Name);
    }

    [Fact]
    public void A_golden_dandelion_pauses_growth_and_is_saved()
    {
        var (server, player) = Arena();
        var calf = server.Mobs.Spawn(MobKind.Cow, 4.5, Floor, 13.5, server.World)!;
        MobManager.MakeBaby(calf);
        calf.AgeTicks = -10;
        player.Inventory.Main[0] = ItemStack.Of("golden_dandelion", 3);
        Assert.True(server.Mobs.Interact(player, calf));
        Assert.True(server.Mobs.Interact(player, calf)); // too soon: nothing
        Assert.Equal((2, true), (player.Inventory.Main[0]!.Count, calf.State.GrowthPaused));
        Tick(server, 45);
        Assert.True(calf.Baby);
        Assert.Equal(-10, calf.AgeTicks);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<MobState>(System.Text.Json.JsonSerializer.Serialize(calf.State))!.GrowthPaused);
        (calf.X, calf.Z) = (4.5, 13.5);
        Assert.True(server.Mobs.Interact(player, calf));
        Tick(server, 12);
        Assert.False(calf.Baby);
        Assert.False(server.Mobs.Interact(player, calf)); // grown up
    }

    [Fact]
    public void A_bucket_takes_a_free_medium_cube_only()
    {
        var (server, player) = Arena();
        player.Inventory.Main[player.Inventory.SelectedSlot] = ItemStack.Of("bucket");
        var full = Cube(server, "dirt");
        server.Mobs.Interact(player, full);
        Assert.Contains(full, server.Mobs.All);
        var free = Cube(server, null, 4.5);
        Assert.True(server.Mobs.Interact(player, free));
        Assert.DoesNotContain(free, server.Mobs.All);
        Assert.Contains(player.Inventory.Main.Slots, s => s?.Type.Name == "minecraft:sulfur_cube_bucket");
    }
}
