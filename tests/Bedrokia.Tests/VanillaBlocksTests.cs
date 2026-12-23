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
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Vanilla blocks: smelting and its experience, copper chests, signs, drops, stacking, orientation, support and cactus.</summary>
public class VanillaBlocksTests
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

    private static ItemStack Item(string name, int count = 1) => ItemStack.Of(name, count) ?? throw new ArgumentException(name);

    private static BlockType Block(string name, params (string Key, object Value)[] states)
    {
        var block = Blocks.ByName(name) ?? throw new ArgumentException(name);
        var values = new OrderedDictionary<string, object>(block.States);
        foreach (var (key, value) in states)
            values[key] = value;
        return Blocks.ByKey(new BlockType(0, block.Name, values).Key) ?? throw new ArgumentException($"{name} has no such state");
    }

    // One action of an inventory request: take `count` from a container slot to an inventory slot.
    private static void TakeFrom(PlayerInventory inventory, byte container, byte slot, byte count, ItemStack stack, byte to)
    {
        var w = new BedrockWriter().VarInt32(-1).VarUInt32(1).VarUInt32(0).Byte(0).Byte(count);
        w.Byte(container).Bool(false).Byte(slot).Int32(stack.NetworkId);
        w.Byte(12).Bool(false).Byte(to).Int32(0);
        w.VarUInt32(0).Int32(0);
        var reader = new BedrockReader(w.ToArray());
        string? refused = null;
        inventory.Rejected = r => refused = r;
        inventory.HandleRequest(ref reader, GameMode.Survival, _ => { });
        Assert.Null(refused);
    }

    [Theory]
    [InlineData("Furnace", "quartz_ore", "quartz")]
    [InlineData("BlastFurnace", "quartz_ore", "quartz")]
    [InlineData("Furnace", "white_terracotta", "white_glazed_terracotta")]
    [InlineData("Furnace", "resin_clump", "resin_brick")]
    [InlineData("Furnace", "deepslate_tiles", "cracked_deepslate_tiles")]
    [InlineData("Furnace", "cherry_leaves", "leaf_litter")]
    [InlineData("BlastFurnace", "copper_spear", "copper_nugget")]
    [InlineData("Furnace", "stripped_cherry_wood", "charcoal")]
    [InlineData("Furnace", "crimson_stem", null)]
    [InlineData("Smoker", "potato", "baked_potato")]
    [InlineData("Smoker", "sand", null)]
    public void Smelting_follows_the_recipes_of_the_game(string furnace, string input, string? output) =>
        Assert.Equal(output, Smelting.Result(furnace, Item(input)));

    [Theory]
    [InlineData("copper_door", 0)]
    [InlineData("andesite_slab", 0)]
    [InlineData("crimson_planks", 0)]
    [InlineData("moss_carpet", 0)]
    [InlineData("oak_boat", 1200)]
    [InlineData("bamboo_chest_raft", 1200)]
    [InlineData("ladder", 300)]
    [InlineData("noteblock", 300)]
    [InlineData("cherry_stairs", 300)]
    [InlineData("stripped_oak_log", 300)]
    [InlineData("dark_oak_sign", 200)]
    [InlineData("pale_oak_hanging_sign", 200)]
    [InlineData("wooden_pickaxe", 200)]
    [InlineData("oak_slab", 150)]
    [InlineData("white_carpet", 67)]
    public void Fuel_burns_as_in_vanilla(string item, int ticks) => Assert.Equal(ticks, Smelting.BurnTicks(Item(item)));

    [Fact]
    public void A_furnace_pays_its_experience_once_when_the_result_is_taken_or_it_breaks()
    {
        var (server, player) = Arena();
        var world = server.World;
        int Orbs() => world.ExperienceOrbs.All.Sum(o => o.Points);
        BlockEntity Smelt(int x)
        {
            world.SetBlock(x, Floor, 4, Blocks.ByName("furnace")!);
            var furnace = BlockEntity.For(Blocks.ByName("furnace")!)!;
            world.SetBlockEntity(x, Floor, 4, furnace);
            furnace.Items![0] = Item("gold_ore", 3); // 1 point each
            furnace.Items[1] = Item("coal");
            server.ContainerChanged(world, x, Floor, 4);
            for (var i = 0; i < 3 * Smelting.FurnaceCookTicks; i++)
                server.TickFurnaces();
            Assert.Equal(3, furnace.Items[2]!.Count);
            return furnace;
        }
        var first = Smelt(4);
        Assert.True(player.TryOpenContainer(world.GetBlock(4, Floor, 4)!, 4, Floor, 4));
        TakeFrom(player.Inventory, 24, 1, 0 + 1, Refuel(first), 5); // the fuel slot pays nothing
        Assert.Equal(0, Orbs());
        TakeFrom(player.Inventory, 26, 2, 1, first.Items![2]!, 6);
        Assert.Equal(3, Orbs());
        TakeFrom(player.Inventory, 26, 2, 1, first.Items![2]!, 7);
        Assert.Equal(3, Orbs()); // paid already
        player.CloseWindow();

        Smelt(6);
        server.SetBlockAndUpdate(6, Floor, 4, Blocks.Air);
        Assert.Equal(6, Orbs());

        Smelt(8);
        var menu = server.FurnaceMenu(world, 8, Floor, 4, "", 5, "x")!;
        player.SendMenu(menu);
        for (var i = 0; i < 4; i++)
            server.Tick();
        TakeFrom(player.Inventory, 7, 2, 1, menu.Inventory[2]!, 8); // a plugin's window
        Assert.Null(menu.Furnace!.Data.GetValueOrDefault("StoredXPInt"));

        static ItemStack Refuel(BlockEntity furnace) => (furnace.Items![1] = Item("coal"))!;
    }
}
