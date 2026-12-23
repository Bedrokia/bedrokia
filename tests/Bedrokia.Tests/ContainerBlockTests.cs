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
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Double chests, hoppers, dispensers, brewing, smithing, looms, shulker boxes and water in blocks.</summary>
public class ContainerBlockTests
{
    private const int Y = 150;

    private sealed class FakeTransport : IGameTransport
    {
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) { }
        public void Disconnect(string reason) { }
    }

    private static BedrokiaServer Arena()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false }, new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        for (var y = Y - 1; y < Y + 6; y++)
            server.World.SetBlock(x, y, z, y < Y ? Blocks.Stone : Blocks.Air);
        return server;
    }

    private static Inventory Put(BedrokiaServer s, int x, int y, int z, string name, params (string, object)[] states)
    {
        var block = Blocks.ByName(name)!;
        foreach (var (key, value) in states)
            block = BedrockConnection.With(block, key, value);
        s.SetBlockAndUpdate(x, y, z, block);
        s.World.SetBlockEntity(x, y, z, BlockEntity.For(block));
        return s.World.GetBlockEntity(x, y, z)!.Items!;
    }

    private static void Ticks(BedrokiaServer s, int n)
    {
        for (var i = 0; i < n; i++)
            s.Tick();
    }

    private static ItemStack Item(string name, int count = 1, short meta = 0) => new(Items.ByName(name)!, count, meta, Blocks.ByName(name)?.NetworkId ?? 0);

    [Fact]
    public void Two_chests_make_one_of_54_slots_until_one_breaks()
    {
        var s = Arena();
        var a = Put(s, 5, Y, 5, "chest", ("minecraft:cardinal_direction", "north"));
        var b = Put(s, 6, Y, 5, "chest", ("minecraft:cardinal_direction", "north"));
        s.World.PairChest(6, Y, 5);
        // Facing north, the player looks south: the east chest is on the left.
        b[0] = Item("diamond");
        a[26] = Item("dirt");
        foreach (var x in new[] { 5, 6 })
        {
            var both = s.World.ContainerItems(x, Y, 5)!;
            Assert.Equal((54, "minecraft:diamond", "minecraft:dirt"), (both.Size, both[0]!.Type.Name, both[53]!.Type.Name));
            Assert.Equal((5, Y, 5), s.World.ContainerAnchor(x, Y, 5));
        }
        var saved = Chunk.Deserialize(0, 0, s.World.LoadedChunk(0, 0)!.Serialize());
        Assert.Equal((6, Y, 5), World.PairOf(saved.GetBlockEntity(5, Y, 5)!, Y));
        s.SetBlockAndUpdate(6, Y, 5, Blocks.Air);
        Assert.Equal(27, s.World.ContainerItems(5, Y, 5)!.Size);
        Assert.Equal("minecraft:dirt", a[26]!.Type.Name);
    }

    [Fact]
    public void A_hopper_pulls_pushes_and_picks_up()
    {
        var s = Arena();
        var top = Put(s, 5, Y + 2, 5, "chest");
        Put(s, 5, Y + 1, 5, "hopper", ("facing_direction", 0), ("toggle_bit", (byte)0));
        var bottom = Put(s, 5, Y, 5, "chest");
        top[3] = Item("dirt", 3);
        Ticks(s, 60);
        Assert.Null(top[3]);
        Assert.Equal(3, bottom[0]!.Count);

        s.SetBlockAndUpdate(5, Y + 2, 5, Blocks.Air);
        s.DropItem(Item("diamond", 5), 5.5f, Y + 2.2f, 5.5f);
        Ticks(s, 80);
        Assert.Equal(5, bottom[1]!.Count);

        // Furnaces: from above the input, from the side the fuel.
        var furnace = Put(s, 8, Y, 8, "furnace");
        var hopper = Put(s, 9, Y, 8, "hopper", ("facing_direction", 4), ("toggle_bit", (byte)0));
        (hopper[0], hopper[1]) = (Item("dirt"), Item("coal"));
        Ticks(s, 20);
        Assert.Equal(("minecraft:coal", null), (furnace[1]?.Type.Name, furnace[0]?.Type.Name));
        Assert.NotNull(hopper[0]);
    }

    [Fact]
    public void Dispensers_shoot_and_droppers_fill_containers()
    {
        var s = Arena();
        Put(s, 5, Y, 5, "dispenser", ("facing_direction", 5))[0] = Item("arrow", 2);
        s.OnRedstoneActivated(s.World, 5, Y, 5, s.World.GetBlock(5, Y, 5)!);
        Assert.Equal("minecraft:arrow", Assert.Single(s.Projectiles.All).Identifier);
        Assert.Equal(1, s.World.ContainerItems(5, Y, 5)![0]!.Count);

        var water = Put(s, 5, Y, 9, "dispenser", ("facing_direction", 5));
        water[0] = Item("water_bucket");
        s.OnRedstoneActivated(s.World, 5, Y, 9, s.World.GetBlock(5, Y, 9)!);
        Assert.True(Fluids.IsSource(s.World.GetBlock(6, Y, 9)));
        Assert.Equal("minecraft:bucket", water[0]!.Type.Name);

        Put(s, 10, Y, 5, "dropper", ("facing_direction", 5))[4] = Item("dirt");
        var chest = Put(s, 11, Y, 5, "chest");
        s.OnRedstoneActivated(s.World, 10, Y, 5, s.World.GetBlock(10, Y, 5)!);
        Assert.Equal("minecraft:dirt", chest[0]!.Type.Name);
    }

    [Fact]
    public void A_brewing_stand_brews_its_bottles()
    {
        var s = Arena();
        var stand = Put(s, 5, Y, 5, "brewing_stand");
        (stand[0], stand[1], stand[4]) = (Item("nether_wart"), Item("potion"), Item("blaze_powder", 2));
        s.WatchFurnace(5, Y, 5, s.World);
        Ticks(s, 390);
        Assert.Equal(0, stand[1]!.Meta);
        Ticks(s, 20);
        Assert.Equal(4, stand[1]!.Meta); // awkward
        Assert.Null(stand[0]);
        Assert.Equal(1, stand[4]!.Count);
        Assert.Equal((byte)1, s.World.GetBlock(5, Y, 5)!.States["brewing_stand_slot_a_bit"]);
        Assert.Equal("minecraft:splash_potion", Brewing.Result(stand[1], Item("gunpowder"))!.Type.Name);
        Assert.Null(Brewing.Result(stand[1], Item("dirt")));
    }

    private static bool Request(PlayerInventory inventory, uint variant, Action<BedrockWriter> body)
    {
        var refused = false;
        inventory.Rejected = _ => refused = true;
        var w = new BedrockWriter().VarInt32(-1).VarUInt32(1).VarUInt32(variant).Byte(0);
        body(w);
        w.VarUInt32(0).Int32(0);
        var reader = new BedrockReader(w.ToArray());
        inventory.HandleRequest(ref reader, GameMode.Survival, _ => { });
        return !refused;
    }

    [Fact]
    public void The_smithing_table_upgrades_and_trims()
    {
        var inventory = new PlayerInventory { SmithingPos = (0, 0, 0) };
        inventory.Ui[PlayerInventory.SmithingInputSlot] = Item("diamond_sword").WithName("Lame");
        inventory.Ui[PlayerInventory.SmithingMaterialSlot] = Item("netherite_ingot", 2);
        var recipe = Recipes.All.Single(r => r.Block == "smithing_table" && r.Outputs.Any(o => o.Type.Name == "minecraft:netherite_sword"));
        Assert.False(Request(inventory, 10, w => w.VarUInt32(recipe.NetworkId).Byte(1))); // no template
        inventory.Ui[PlayerInventory.SmithingTemplateSlot] = Item("netherite_upgrade_smithing_template");
        Assert.True(Request(inventory, 10, w => w.VarUInt32(recipe.NetworkId).Byte(1)));
        Assert.Equal(("minecraft:netherite_sword", "Lame"), (inventory.Ui[50]!.Type.Name, inventory.Ui[50]!.CustomName));
        Assert.Equal(1, inventory.Ui[PlayerInventory.SmithingMaterialSlot]!.Count);

        var trim = Recipes.All.Single(r => r.Block == "smithing_table" && r.Outputs.Count == 0);
        var made = Recipes.SmithingResult(trim, Item("iron_boots"), Item("gold_ingot"), Item("vex_armor_trim_smithing_template"));
        var nbt = (OrderedDictionary<string, object>)made.Nbt!["Trim"];
        Assert.Equal(("gold", "vex"), (nbt["Material"], nbt["Pattern"]));
    }

    [Fact]
    public void The_loom_adds_patterns()
    {
        var inventory = new PlayerInventory { LoomPos = (0, 0, 0) };
        inventory.Ui[PlayerInventory.LoomInputSlot] = Item("banner", 2, 15);
        inventory.Ui[PlayerInventory.LoomDyeSlot] = Item("red_dye");
        Assert.False(Request(inventory, 15, w => w.String("cre").Byte(1))); // needs the creeper pattern
        Assert.True(Request(inventory, 15, w => w.String("bs").Byte(1)));
        var pattern = (OrderedDictionary<string, object>)((NbtList)inventory.Ui[50]!.Nbt!["Patterns"]).Values.Single();
        Assert.Equal(("bs", 1), (pattern["Pattern"], pattern["Color"]));
        Assert.Equal(1, inventory.Ui[PlayerInventory.LoomInputSlot]!.Count);
    }

    [Fact]
    public void A_shulker_box_keeps_its_contents_in_its_item()
    {
        var s = Arena();
        var box = Put(s, 5, Y, 5, "undyed_shulker_box");
        box[7] = Item("diamond", 9).WithName("Trésor");
        var item = s.World.GetBlockEntity(5, Y, 5)!.OnItem(Item("undyed_shulker_box"));
        s.SetBlockAndUpdate(5, Y, 5, Blocks.Air);
        s.SetBlockAndUpdate(5, Y, 5, item.Block!);
        s.PlaceShulker(s.World, 5, Y, 5, item, 1);
        var back = s.World.ContainerItems(5, Y, 5)![7]!;
        Assert.Equal((9, "Trésor"), (back.Count, back.CustomName));
        Assert.False(BlockEntity.Accepts("ShulkerBox", 0, item));
    }

    [Fact]
    public void Water_shares_a_fence_flows_out_is_saved_and_stays_when_it_breaks()
    {
        var s = Arena();
        s.SetBlockAndUpdate(5, Y, 5, Blocks.ByName("oak_fence")!);
        var dry = s.World.LoadedChunk(0, 0)!.NetworkPayload(false).Item2;
        s.SetWaterlogged(s.World, 5, Y, 5, true);
        Assert.NotEqual(dry, s.World.LoadedChunk(0, 0)!.NetworkPayload(false).Item2);
        Ticks(s, 10);
        Assert.True(Fluids.IsLiquid(s.World.GetBlock(6, Y, 5)));
        Assert.True(Chunk.Deserialize(0, 0, s.World.LoadedChunk(0, 0)!.Serialize()).IsWaterlogged(5, Y, 5));
        s.SetBlockAndUpdate(5, Y, 5, Blocks.Air);
        Ticks(s, 2);
        Assert.False(s.World.IsWaterlogged(5, Y, 5));
        Assert.True(Fluids.IsSource(s.World.GetBlock(5, Y, 5)));
    }

    [Fact]
    public void Every_slab_has_its_double()
    {
        var missing = Enumerable.Range(0, Blocks.Count).Select(i => Blocks.ById((ushort)i).Name).Distinct().Where(n => n.EndsWith("_slab") && !n.Contains("double"))
            .Where(n => BedrockConnection.DoubleSlab(Blocks.ByName(n)!) is null).ToList();
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    }
}
