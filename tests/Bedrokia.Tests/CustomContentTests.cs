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
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom;
using Bedrokia.Server.Game.Custom.Blocks;
using Bedrokia.Server.Game.Custom.Items;

namespace Bedrokia.Tests;

[Collection("Custom registries")] // both fill the same static registries
public class CustomContentTests
{
    [Fact]
    public void Selection_box_is_sent_as_origin_and_size_not_as_boxes()
    {
        var nbt = new SelectionBoxBlockComponent(true, [-8, 0, -6.5f], [16, 12, 13]).BuildNbt();

        Assert.False(nbt.ContainsKey("boxes"));
        var origin = Assert.IsType<NbtList>(nbt["origin"]);
        var size = Assert.IsType<NbtList>(nbt["size"]);
        Assert.Equal((Nbt.Float, Nbt.Float), (origin.ElementType, size.ElementType));
        Assert.Equal([-8f, 0f, -6.5f], origin.Values);
        Assert.Equal([16f, 12f, 13f], size.Values);
    }

    [Fact]
    public void Custom_item_builder_creates_weapon_with_correct_components()
    {
        var sword = CustomItemBuilder.CreateWeapon("custom:ruby_blade", "Ruby Blade", "ruby_blade", 9, 1200)
            .SetFoil(true)
            .Build();

        Assert.Equal("custom:ruby_blade", sword.Identifier);
        Assert.Equal("Ruby Blade", sword.DisplayName);
        Assert.True(sword.HasProperty(PropertyComponentIds.Damage));
        Assert.True(sword.HasProperty(PropertyComponentIds.HandEquipped));
        Assert.True(sword.HasProperty(PropertyComponentIds.Foil));
        Assert.True(sword.HasComponent(ItemComponentIds.Durability));

        var damageProp = sword.GetProperty<DamageItemProperty>();
        Assert.NotNull(damageProp);
        Assert.Equal(9, damageProp.Damage);

        var duraComp = sword.GetComponent<DurabilityItemComponent>();
        Assert.NotNull(duraComp);
        Assert.Equal(1200, duraComp.MaxDurability);
    }

    [Fact]
    public void Custom_item_builder_creates_armor_with_correct_components()
    {
        var chestplate = CustomItemBuilder.CreateArmor("custom:ruby_chestplate", "Ruby Chestplate", "ruby_chestplate", "slot.armor.chest", 7, 750)
            .Build();

        Assert.Equal("custom:ruby_chestplate", chestplate.Identifier);
        Assert.True(chestplate.HasComponent(ItemComponentIds.Armor));
        Assert.True(chestplate.HasComponent(ItemComponentIds.Wearable));
        Assert.True(chestplate.HasComponent(ItemComponentIds.Durability));

        var armorComp = chestplate.GetComponent<ArmorItemComponent>();
        Assert.NotNull(armorComp);
        Assert.Equal(7, armorComp.Protection);

        var wearableComp = chestplate.GetComponent<WearableItemComponent>();
        Assert.NotNull(wearableComp);
        Assert.Equal("slot.armor.chest", wearableComp.Slot);
    }

    [Fact]
    public void Custom_item_builder_creates_food_with_correct_components()
    {
        var food = CustomItemBuilder.CreateFood("custom:ruby_apple", "Ruby Apple", "ruby_apple", 8, 14.4f, canAlwaysEat: true)
            .SetUseAnimation(UseAnimation.Eat)
            .Build();

        Assert.Equal("custom:ruby_apple", food.Identifier);
        Assert.True(food.HasComponent(ItemComponentIds.Food));
        Assert.True(food.HasProperty(PropertyComponentIds.UseAnimation));

        var foodComp = food.GetComponent<FoodItemComponent>();
        Assert.NotNull(foodComp);
        Assert.Equal(8, foodComp.Nutrition);
        Assert.Equal(14.4f, foodComp.SaturationModifier);
        Assert.True(foodComp.CanAlwaysEat);
    }

    [Fact]
    public void Custom_item_nbt_generation_matches_bedrock_format()
    {
        var item = CustomItemBuilder.CreateTool("custom:ruby_pickaxe", "Ruby Pickaxe", "ruby_pickaxe", 4, 1500)
            .SetCreativeInfo(CreativeCategory.Items, "itemGroup.name.pickaxe")
            .Build();

        var nbt = item.ToNbt();
        Assert.True(nbt.ContainsKey("components"));

        var components = (OrderedDictionary<string, object>)nbt["components"];
        Assert.True(components.ContainsKey("item_properties"));

        var itemProps = (OrderedDictionary<string, object>)components["item_properties"];
        Assert.True(itemProps.ContainsKey("minecraft:icon"));
        Assert.True(itemProps.ContainsKey("max_stack_size"));
        Assert.True(itemProps.ContainsKey("hand_equipped"));
        Assert.True(components.ContainsKey("minecraft:display_name"));
        Assert.True(components.ContainsKey("minecraft:durability"));
        Assert.True(components.ContainsKey("minecraft:digger"));
    }

    [Fact]
    public void Custom_items_of_a_group_unfold_together_in_the_creative_inventory()
    {
        foreach (var (id, group) in new[] { ("group_a", "My gems"), ("group_b", "My gems"), ("group_c", "itemGroup.name.sword"), ("group_d", "") })
            CustomItemBuilder.Create("custom:" + id).SetDisplayName(id).SetIcon(id).SetCreativeInfo(CreativeCategory.Equipment, group).Register();

        // Read like a client: the groups, then the items with the number of theirs.
        var r = new BedrockReader(Items.CreativeContentPacket);
        r.VarUInt32();
        var groups = new List<(byte Tab, string Name, int Icon)>();
        for (var left = r.VarUInt32(); left > 0; left--)
            groups.Add((r.Byte(), r.String(), Stack(ref r)));
        var groupOf = new Dictionary<int, int>();
        for (var left = r.VarUInt32(); left > 0; left--)
        {
            r.VarUInt32();
            var item = Stack(ref r);
            groupOf[item] = (int)r.VarUInt32();
        }
        Assert.Equal(0, r.Remaining);

        int Id(string name) => Items.ByName("custom:" + name)!.RuntimeId;
        var gems = Assert.Single(groups, g => g.Name == "My gems");
        Assert.Equal(((byte)3, Id("group_a")), (gems.Tab, gems.Icon));
        Assert.Equal(groups.IndexOf(gems), groupOf[Id("group_a")]);
        Assert.Equal(groups.IndexOf(gems), groupOf[Id("group_b")]);
        Assert.Equal("itemGroup.name.sword", groups[groupOf[Id("group_c")]].Name);
        Assert.Equal("", groups[groupOf[Id("group_d")]].Name);

        static int Stack(ref BedrockReader r)
        {
            var id = r.VarInt32();
            r.Bytes(2);
            r.VarUInt32();
            r.VarInt32();
            r.Bytes((int)r.VarUInt32());
            return id;
        }
    }

    [Fact]
    public void Custom_item_registration_updates_runtime_id_and_packets()
    {
        var initialItemCount = Items.Count;
        var initialCreativeCount = Items.CreativeItemCount;

        var customItem = CustomItemBuilder.Create("custom:ruby_gem")
            .SetDisplayName("Ruby Gem")
            .SetIcon("ruby_gem")
            .SetMaxStackSize(64)
            .SetCreativeInfo(CreativeCategory.Items)
            .Build();

        var registered = CustomItemRegistry.Register(customItem);

        Assert.Same(customItem, registered);
        Assert.True(customItem.RuntimeId >= 10000);
        Assert.Same(customItem, CustomItemRegistry.Get("custom:ruby_gem"));
        Assert.Same(customItem, CustomItemRegistry.GetByRuntimeId(customItem.RuntimeId));

        Assert.Equal(initialItemCount + 1, Items.Count);
        Assert.Equal(initialCreativeCount + 1, Items.CreativeItemCount);

        var itemType = Items.ByName("custom:ruby_gem");
        Assert.NotNull(itemType);
        Assert.Equal(customItem.RuntimeId, itemType.RuntimeId);
        Assert.Equal("custom:ruby_gem", itemType.Name);

        var stack = ItemStack.Of("custom:ruby_gem", 5);
        Assert.NotNull(stack);
        Assert.Equal(5, stack.Count);
        Assert.Equal(customItem.RuntimeId, stack.Type.RuntimeId);
    }

    [Fact]
    public void Custom_block_builder_creates_block_and_permutations()
    {
        var block = CustomBlockBuilder.Create("custom:ruby_lamp")
            .SetDisplayName("Ruby Lamp")
            .SetLightEmission(15)
            .SetDestructibleByMining(1.5f)
            .AddProperty(new BlockProperty("custom:lit", [false, true]))
            .AddPermutation(new BlockPermutation("q.block_property('custom:lit') == true",
                [new LightEmissionBlockComponent(15)]))
            .AddPermutation(new BlockPermutation("q.block_property('custom:lit') == false",
                [new LightEmissionBlockComponent(0)]))
            .Build();

        Assert.Equal("custom:ruby_lamp", block.Identifier);
        Assert.Equal("Ruby Lamp", block.DisplayName);
        Assert.Single(block.Properties);
        Assert.Equal(2, block.Permutations.Count);

        var states = block.GetStateCombinations();
        Assert.Equal(2, states.Count);
        Assert.Contains(states, s => (bool)s["custom:lit"] == false);
        Assert.Contains(states, s => (bool)s["custom:lit"] == true);
    }

    /// <summary>Without them the client shows "item.black_wool_slab.name" and no texture.</summary>
    [Fact]
    public void Data_driven_vanilla_blocks_are_described_with_the_ids_of_the_item_list()
    {
        var vanilla = CustomBlockRegistry.GetDefinitions().Where(d => d.Name.StartsWith("minecraft:")).ToList();
        Assert.Equal(125, vanilla.Count);
        var data = Items.Resource("vanilla_block_definitions.nbt");
        Assert.Equal(data, Nbt.Write(Nbt.ReadAll(data, network: true)[0], network: true)); // what the client gets is what BDS sends
        Assert.Contains(vanilla, d => d.Name == "minecraft:light_gray_wool_stairs");
        Assert.All(vanilla, d =>
        {
            var id = (int)((OrderedDictionary<string, object>)d.Nbt["vanilla_block_data"])["block_id"];
            Assert.NotNull(Blocks.ByName(d.Name));
            var item = (int)Items.ByName(d.Name)!.RuntimeId;
            Assert.True(item == 255 - id || item > 0, d.Name); // two plants have an item id of their own
        });
    }

    [Fact]
    public void Custom_block_nbt_generation_contains_correct_structure()
    {
        var block = CustomBlockBuilder.Create("custom:ruby_ore")
            .SetDisplayName("Ruby Ore")
            .SetDestructibleByMining(3.0f)
            .SetGeometry("geometry.cube")
            .SetLightEmission(3)
            .Build();

        var nbt = block.ToNbt(1001);

        // Dragonfly's layout: the name is sent next to the NBT, no empty lists, no unknown keys (they crashed the client).
        Assert.Equal(["components", "molangVersion", "menu_category", "vanilla_block_data"], nbt.Keys);
        Assert.Equal(1001, ((OrderedDictionary<string, object>)nbt["vanilla_block_data"])["block_id"]);

        var comps = (OrderedDictionary<string, object>)nbt["components"];
        Assert.True(comps.ContainsKey("minecraft:destructible_by_mining"));
        Assert.True(comps.ContainsKey("minecraft:geometry"));
        Assert.Equal((byte)3, ((OrderedDictionary<string, object>)comps["minecraft:light_emission"])["emission"]);
        Assert.False(comps.ContainsKey("minecraft:breathability"));
        Assert.True(((OrderedDictionary<string, object>)comps["minecraft:material_instances"]).ContainsKey("mappings"));
    }

    [Fact]
    public void Custom_items_are_data_driven_and_block_items_are_plain()
    {
        var gem = CustomItemBuilder.Create("custom:entry_gem").WithIcon("entry_gem").Register().ToItemType();
        Assert.True(gem.ComponentBased);
        Assert.Equal(1, gem.Version);
        var properties = (OrderedDictionary<string, object>)((OrderedDictionary<string, object>)gem.Data["components"])["item_properties"];
        Assert.Equal("entry_gem", ((OrderedDictionary<string, object>)((OrderedDictionary<string, object>)properties["minecraft:icon"])["textures"])["default"]);

        CustomBlockBuilder.Create("custom:entry_block").Register();
        var blockItem = CustomItemRegistry.Get("custom:entry_block")!.ToItemType();
        Assert.False(blockItem.ComponentBased);
        Assert.Equal(2, blockItem.Version);
    }

    [Fact]
    public void Custom_block_registration_registers_in_blocks_and_item_registry()
    {
        var block = CustomBlockBuilder.Create("custom:ruby_block")
            .SetDisplayName("Block of Ruby")
            .SetDestructibleByMining(5.0f)
            .SetGeometry("geometry.cube")
            .Build();

        CustomBlockRegistry.Register(block);

        Assert.NotNull(CustomBlockRegistry.Get("custom:ruby_block"));
        var definitions = CustomBlockRegistry.GetDefinitions();
        Assert.Contains(definitions, d => d.Name == "custom:ruby_block");

        var blockType = Blocks.ByName("custom:ruby_block");
        Assert.NotNull(blockType);
        Assert.Equal("custom:ruby_block", blockType.Name);

        var byNetworkId = Blocks.ByNetworkId(blockType.NetworkId);
        Assert.NotNull(byNetworkId);
        Assert.Equal("custom:ruby_block", byNetworkId.Name);

        var blockItem = CustomItemRegistry.Get("custom:ruby_block");
        Assert.NotNull(blockItem);
        Assert.True(blockItem.HasComponent(ItemComponentIds.BlockPlacer));

        var placer = blockItem.GetComponent<BlockPlacerItemComponent>();
        Assert.NotNull(placer);
        Assert.Equal("custom:ruby_block", placer.Block);
    }

    [Fact]
    public void Start_game_packet_serializes_custom_blocks_correctly()
    {
        var data = new Packets.StartGameData(
            EntityId: 1,
            GameMode: 0,
            X: 0,
            Y: 64,
            Z: 0,
            SpawnX: 0,
            SpawnY: 64,
            SpawnZ: 0,
            WorldName: "Test",
            Time: 1000,
            CustomBlocks: CustomBlockRegistry.GetDefinitions()
        );

        var packet = Packets.StartGame(data);
        Assert.NotNull(packet);
        Assert.True(packet.Length > 100);

        var reader = new BedrockReader(packet);
        var packetId = reader.VarUInt32();
        Assert.Equal((uint)PacketId.StartGame, packetId);
    }

    [Fact]
    public void Conditions_of_permutations_use_the_name_the_client_knows()
    {
        var block = CustomBlockBuilder.Create("test:turned").WithProperty("test:rotation", 2, 3)
            .WithPermutation("q.block_property('test:rotation') == 3", new TransformationBlockComponent(RotationY: 180)).Register();
        var nbt = block.ToNbt(1);
        var permutation = (OrderedDictionary<string, object>)((NbtList)nbt["permutations"]).Values[0];
        Assert.Equal("q.block_state('test:rotation') == 3", permutation["condition"]);
        Assert.True(((OrderedDictionary<string, object>)nbt["components"]).ContainsKey("minecraft:on_player_placing"));
    }

    [Fact]
    public void Block_transformation_is_sent_in_the_network_form()
    {
        var nbt = new TransformationBlockComponent(RotationY: 270).BuildNbt();
        Assert.Equal(3, nbt["RY"]); // quarter turns, as Customies: the pack's JSON form made the client refuse every custom block
        Assert.Equal(1f, nbt["SX"]);
        Assert.False(nbt.ContainsKey("rotation"));
        Assert.IsType<byte>(new LightEmissionBlockComponent(15).BuildNbt()["emission"]);
    }

    // The client reads an integer speed (a float one left the tool as slow as a hand) and the block's tags beside its components.
    [Theory]
    [InlineData("pickaxe", "stone")]
    [InlineData("pickaxe", "diamond_ore")]
    [InlineData("axe", "oak_log")]
    [InlineData("shovel", "dirt")]
    [InlineData("shovel", "sand")]
    [InlineData("hoe", "hay_block")]
    [InlineData("sword", "web")]
    [InlineData("shears", "white_wool")]
    [InlineData("pickaxe axe shovel", "gravel")]
    public void A_custom_tool_mines_as_its_kind_for_the_client_and_the_server(string kind, string vanilla)
    {
        string[] tags = [.. kind.Split(' ').Select(k => $"minecraft:is_{k}_item_destructible")];
        var item = CustomItemBuilder.Create("tooltest:tool").WithDigger([.. tags.Select(t => new DestroySpeed($"query.any_tag('{t}')", 10))]).Build();
        var sent = Nbt.ReadAll(Nbt.Write(item.ToNbt(), true), true)[0];
        var digger = (OrderedDictionary<string, object>)((OrderedDictionary<string, object>)sent["components"])["minecraft:digger"];
        Assert.All(((NbtList)digger["destroy_speeds"]).Values, s => Assert.Equal(10, Assert.IsType<int>(((OrderedDictionary<string, object>)s)["speed"])));

        DropRules.RegisterTool("minecraft:disc_fragment_5", kind, 3, 10); // stands in for the item: registering one here disturbs the tests running beside
        var tool = ItemStack.Of("disc_fragment_5")!;
        var target = Blocks.ByName(vanilla)!;
        var speed = vanilla == "web" ? 15 : 10;
        Assert.Equal((int)Math.Ceiling(DropRules.HardnessOf(target) * 30.0 / speed), DropRules.BreakTicks(target, tool));
        Assert.NotEmpty(DropRules.Drops(target, tool, new Random(1)));
    }

    [Fact]
    public void A_custom_block_tells_its_tool_and_takes_its_own_time()
    {
        CustomBlockBuilder.Create("tooltest:ore").WithHardness(4).WithTags("tag:minecraft:is_pickaxe_item_destructible").Register();
        var sent = CustomBlockRegistry.GetDefinitions().Single(d => d.Name == "tooltest:ore").Nbt;
        Assert.Equal(["minecraft:is_pickaxe_item_destructible"], ((NbtList)sent["blockTags"]).Values);
        var ore = Blocks.ByName("tooltest:ore")!;
        Assert.Equal((120, 15, 120), (DropRules.BreakTicks(ore, null), DropRules.BreakTicks(ore, ItemStack.Of("diamond_pickaxe")), DropRules.BreakTicks(ore, ItemStack.Of("diamond_shovel"))));
    }
}
