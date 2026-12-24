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
        var closed = new BedrockReader([BedrockConnection.WindowContainer, 0, 1]); // the client's answer: the next window waits for it
        player.HandleInGamePacket(PacketId.ContainerClose, ref closed);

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

    // Uses `item` on a block face as the client does, through placing or stacking.
    private static void Use(BedrockConnection player, string item, int x, int y, int z, int face, int count = 1)
    {
        if (player.Inventory.Held?.Type.Name != "minecraft:" + item)
            player.Inventory.Main[player.Inventory.SelectedSlot] = Item(item, count);
        var block = BedrockConnection.PlacedBlock(player.Inventory.Held)!;
        object? Call(string method, params object[] args) =>
            typeof(BedrockConnection).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, args);
        if ((bool)Call("TryStack", x, y, z, face, block)!)
            return;
        var (dx, dy, dz) = BedrockConnection.FaceOffset(face);
        Call("PlaceBlock", x + dx, y + dy, z + dz, block, face, 0.5f);
    }

    [Fact]
    public void Copper_chests_store_pair_and_open()
    {
        var (server, player) = Arena();
        foreach (var name in new[] { "copper_chest", "exposed_copper_chest", "weathered_copper_chest", "oxidized_copper_chest",
                     "waxed_copper_chest", "waxed_exposed_copper_chest", "waxed_weathered_copper_chest", "waxed_oxidized_copper_chest" })
            Assert.Equal(27, BlockEntity.For(Blocks.ByName(name)!)!.Items!.Size);
        Use(player, "copper_chest", 7, Floor - 1, 4, 1, 2);
        Use(player, "copper_chest", 8, Floor - 1, 4, 1);
        Assert.Equal(54, server.World.ContainerItems(7, Floor, 4)!.Size);
        Assert.True(player.TryOpenContainer(server.World.GetBlock(7, Floor, 4)!, 7, Floor, 4));
        player.CloseWindow();
    }

    [Fact]
    public void A_shelf_swaps_its_three_places_with_the_hand_and_drops_them()
    {
        var (server, player) = Arena();
        var world = server.World;
        server.SetBlockAndUpdate(8, Floor, 5, Block("poplar_shelf", ("minecraft:cardinal_direction", "north")));
        void Click(float x)
        {
            typeof(BedrockConnection).GetField("_clickedAt", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(player, (x, 0.5f, 0f));
            typeof(BedrockConnection).GetMethod("UseMachine", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, [world.GetBlock(8, Floor, 5)!, 8, Floor, 5, 2]);
        }
        player.Inventory.Main[player.Inventory.SelectedSlot] = Item("dirt", 12);
        Click(0.9f); // seen from the north, east is on the left
        Assert.Null(player.Inventory.Held);
        var shelf = world.GetBlockEntity(8, Floor, 5)!;
        Assert.Equal(12, shelf.Items![0]!.Count);
        var sent = ((NbtList)shelf.NetworkNbt(8, Floor, 5)["Items"]).Values.Cast<OrderedDictionary<string, object>>().Select(i => i["Name"]);
        Assert.Equal(["minecraft:dirt", "", ""], sent);
        Click(0.9f);
        Assert.Equal(12, player.Inventory.Held!.Count);

        server.SetBlockAndUpdate(8, Floor - 1, 5, Blocks.ByName("redstone_block")!);
        for (var i = 0; i < 4; i++)
            server.Tick();
        Assert.Equal(1, Convert.ToInt32(world.GetBlock(8, Floor, 5)!.States["powered_bit"]));
        player.Inventory.Main[8] = Item("stone", 5);
        Click(0.9f);
        Assert.Equal(5, shelf.Items![2]!.Count);
        Assert.Null(player.Inventory.Main[8]);
        player.Position = (8.5f, Floor + BedrockConnection.EyeHeight, 3.5f);
        typeof(BedrockConnection).GetMethod("BreakBlock", BindingFlags.NonPublic | BindingFlags.Instance, [typeof(int), typeof(int), typeof(int)])!.Invoke(player, [8, Floor, 5]);
        Assert.Contains(world.DroppedItems.All, d => d.Stack.Type.Name == "minecraft:stone" && d.Stack.Count == 5);
    }

    [Fact]
    public void Every_sign_places_its_block_and_drops_its_item()
    {
        foreach (var wood in new[] { "oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove", "cherry", "pale_oak", "poplar", "bamboo", "crimson", "warped" })
        foreach (var kind in new[] { "_sign", "_hanging_sign" })
        {
            var item = Item(wood + kind);
            var block = BedrockConnection.PlacedBlock(item);
            Assert.True(block is not null, item.Type.Name);
            Assert.Equal(item.Type.Name, DropRules.Drops(block!, null, new Random(1)).Single().Type.Name);
        }
    }

    [Theory]
    [InlineData("quartz_ore", "wooden_pickaxe", "quartz", 1)]
    [InlineData("ender_chest", "wooden_pickaxe", "obsidian", 8)]
    [InlineData("campfire", null, "charcoal", 2)]
    [InlineData("crimson_nylium", "wooden_pickaxe", "netherrack", 1)]
    [InlineData("amethyst_cluster", "wooden_pickaxe", "amethyst_shard", 4)]
    [InlineData("waxed_double_cut_copper_slab", "stone_pickaxe", "waxed_cut_copper_slab", 2)]
    [InlineData("sculk", "wooden_hoe", null, 0)]
    [InlineData("infested_stone", "wooden_pickaxe", null, 0)]
    [InlineData("tube_coral", null, null, 0)]
    public void Blocks_drop_as_in_vanilla(string block, string? tool, string? drop, int count)
    {
        var drops = DropRules.Drops(Blocks.ByName(block)!, tool is null ? null : Item(tool), new Random(1));
        Assert.Equal((drop, count), (drops.FirstOrDefault()?.Type.Name["minecraft:".Length..], drops.Sum(d => d.Count)));
    }

    [Theory]
    [InlineData("red_candle")]
    [InlineData("pink_petals")]
    [InlineData("leaf_litter")]
    [InlineData("sea_pickle")]
    [InlineData("turtle_egg")]
    public void Small_blocks_stack_up_to_four_and_drop_their_count(string name)
    {
        var (server, player) = Arena();
        for (var i = 0; i < 4; i++)
            Use(player, name, 8, Floor - 1, 4, 1, 6);
        var block = server.World.GetBlock(8, Floor, 4)!;
        Assert.Equal((4, 2), (VanillaPlacement.Pieces(block), player.Inventory.Held!.Count));
        Assert.Null(VanillaPlacement.OneMore(block));
        Assert.Equal(name == "turtle_egg" ? 0 : 4, DropRules.Drops(block, null, new Random(1)).Sum(d => d.Count));
    }

    [Fact]
    public void Blocks_turn_to_the_clicked_face_and_need_a_holder()
    {
        var (server, player) = Arena();
        var world = server.World;
        world.SetBlock(8, Floor + 1, 5, Blocks.Stone);
        string? At(int x, int y, int z, string state) => world.GetBlock(x, y, z)!.States.GetValueOrDefault(state)?.ToString();
        void Clear() => server.SetBlockAndUpdate(8, Floor + 1, 4, Blocks.Air);

        Use(player, "vine", 8, Floor + 1, 5, 2);
        Assert.Equal("1", At(8, Floor + 1, 4, "vine_direction_bits")); // the wall is to the south
        Clear();
        Use(player, "amethyst_cluster", 8, Floor + 1, 5, 2);
        Assert.Equal("north", At(8, Floor + 1, 4, "minecraft:block_face"));
        Clear();
        Use(player, "ladder", 8, Floor + 1, 5, 2);
        Assert.Equal("minecraft:ladder", world.GetBlock(8, Floor + 1, 4)!.Name);
        server.SetBlockAndUpdate(8, Floor + 1, 5, Blocks.Air);
        Assert.True(world.GetBlock(8, Floor + 1, 4)!.IsAir); // its wall went

        world.SetBlock(8, Floor, 5, Blocks.Stone);
        Use(player, "poppy", 8, Floor, 5, 1);
        Assert.True(world.GetBlock(8, Floor + 1, 5)!.IsAir); // not on stone
        Use(player, "poppy", 7, Floor - 1, 5, 1);
        Assert.Equal("minecraft:poppy", world.GetBlock(7, Floor, 5)!.Name);
    }

    [Fact]
    public void A_cactus_breaks_beside_a_solid_block_and_destroys_items()
    {
        var (server, _) = Arena();
        var world = server.World;
        world.SetBlock(8, Floor - 1, 8, Blocks.ByName("sand")!);
        world.SetBlock(8, Floor, 8, Blocks.ByName("cactus")!);
        server.DropItem(Item("dirt"), 8.5f, Floor + 1.1f, 8.5f, velocity: (0, 0, 0));
        for (var i = 0; i < 40; i++)
            server.Tick();
        Assert.Empty(world.DroppedItems.All);
        server.SetBlockAndUpdate(9, Floor, 8, Blocks.Stone);
        Assert.True(world.GetBlock(8, Floor, 8)!.IsAir);
    }

    [Fact]
    public void Fences_join_and_stairs_make_corners()
    {
        var (server, _) = Arena();
        var world = server.World;
        server.SetBlockAndUpdate(4, Floor, 4, Blocks.ByName("oak_fence")!);
        server.SetBlockAndUpdate(5, Floor, 4, Blocks.ByName("birch_fence")!);
        Assert.Equal((1, 0), (Convert.ToInt32(world.GetBlock(4, Floor, 4)!.States["minecraft:connection_east"]), Convert.ToInt32(world.GetBlock(4, Floor, 4)!.States["minecraft:connection_west"])));
        server.SetBlockAndUpdate(8, Floor, 8, Block("oak_stairs", ("weirdo_direction", 3))); // climbs north
        server.SetBlockAndUpdate(8, Floor, 7, Block("oak_stairs", ("weirdo_direction", 1))); // west, in front
        Assert.Equal("outer_left", world.GetBlock(8, Floor, 8)!.States["minecraft:corner"]);
    }
}
