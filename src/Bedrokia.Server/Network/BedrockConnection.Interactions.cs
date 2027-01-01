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
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom.Items;

namespace Bedrokia.Server.Network;

/// <summary>
/// Right click on blocks and with items on blocks, following Dragonfly's (MIT) block/*.go Activate and
/// item/*.go UseOnBlock: doors, trapdoors, gates, levers, buttons, beds, tables and containers; hoes, shovels,
/// bone meal, flint and steel, buckets, seeds.
/// </summary>
public sealed partial class BedrockConnection
{
    private const int LevelEventClick = 1000, LevelEventDoor = 1003, LevelEventFizz = 1004, LevelEventCropGrowth = 2005;

    /// <summary>Bed this player last slept in: their respawn point while it exists.</summary>
    public (int X, int Y, int Z)? BedSpawn { get; private set; }

    // The world of BedSpawn or AnchorSpawn.
    private World? _spawnWorld;
    private World? SpawnWorld => _spawnWorld is not null && _server.Worlds.Contains(_spawnWorld) ? _spawnWorld : null;

    /// <summary>Uses the clicked block; returns false if it does nothing (then the held item is used or placed).</summary>
    private bool UseBlock(BlockType block, int x, int y, int z, int face = 0)
    {
        if (_server.Events.HasPlayerInteractBlock)
        {
            var interactEv = new PlayerInteractBlockEvent(this, new BlockPos(x, y, z), block, face);
            if (!_server.Events.OnPlayerInteractBlock(interactEv))
            {
                Send(Packets.UpdateBlock(x, y, z, (World.GetBlock(x, y, z) ?? block).NetworkId)); // the plugin may have changed it
                return true;
            }
        }
        var name = block.Name;
        if (UseSign(x, y, z, face))
            return true;
        // Mobs on a lead get tied to the fence.
        if (name.EndsWith("_fence") && _server.Mobs.TieToFence(this, x, y, z))
            return true;
        if (TryOpenContainer(block, x, y, z) || PoseStatue(block, x, y, z) || UseVault(block, x, y, z))
            return true;
        if (UseMachine(block, x, y, z, face))
            return true;
        // A custom crafting table: the vanilla crafting screen, for its own recipes too.
        if (Game.Custom.Blocks.CustomBlockRegistry.Get(name)?.Components.GetValueOrDefault(Game.Custom.Blocks.BlockComponentIds.CraftingTable) is Game.Custom.Blocks.CraftingTableBlockComponent table)
        {
            OpenCustomCraftingTable(table.CraftingTags);
            return true;
        }
        if (UseNatureBlock(block, x, y, z))
            return true;
        switch (name)
        {
            case "minecraft:enchanting_table":
                OpenEnchantingTable(x, y, z);
                return true;
            case "minecraft:anvil" or "minecraft:chipped_anvil" or "minecraft:damaged_anvil":
                OpenAnvil(x, y, z);
                return true;
            case "minecraft:crafting_table":
                Inventory.CraftingTableOpen = true;
                Inventory.CraftingTags = ["crafting_table"];
                Send(OpenWindow(InventoryPackets.WindowCraftingTable, InventoryPackets.ContainerTypeWorkbench, x, y, z));
                return true;
            case "minecraft:grindstone":
                Inventory.GrindstoneOpen = true;
                Inventory.GrindstonePos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowGrindstone, InventoryPackets.ContainerTypeGrindstone, x, y, z));
                return true;
            case "minecraft:stonecutter_block" or "minecraft:stonecutter":
                Inventory.StonecutterOpen = true;
                Inventory.StonecutterPos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowStonecutter, InventoryPackets.ContainerTypeStonecutter, x, y, z));
                return true;
            case "minecraft:smithing_table":
                Inventory.SmithingPos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowSmithing, InventoryPackets.ContainerTypeSmithing, x, y, z));
                return true;
            case "minecraft:loom":
                Inventory.LoomPos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowLoom, InventoryPackets.ContainerTypeLoom, x, y, z));
                return true;
            case "minecraft:bed" when World.Dimension == 1: // beds explode in the Nether
                _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World);
                if (BlockPlacement.OtherHalf(block, x, y, z) is { } head && World.GetBlock(head.X, head.Y, head.Z)?.Name == name)
                    _server.SetBlockAndUpdate(head.X, head.Y, head.Z, Blocks.Air, World);
                _server.Explode(x + 0.5, y + 0.5, z + 0.5, 5, World);
                return true;
            case "minecraft:bed":
                UseBed(block, x, y, z);
                return true;
            case "minecraft:lever":
                _server.SetBlockAndUpdate(x, y, z, Toggle(block, "open_bit"), World);
                _server.BroadcastIn(World, Packets.LevelEvent(LevelEventClick, x, y, z, 0));
                return true;
        }
        if (name.EndsWith("_repeater") && block.States.TryGetValue("repeater_delay", out var delay))
        {
            _server.SetBlockAndUpdate(x, y, z, With(block, "repeater_delay", (Convert.ToInt32(delay) + 1) & 3), World);
            return true;
        }
        if (name == "minecraft:noteblock")
            return World.Redstone?.TuneNote(x, y, z, this) == true;
        if (name is "minecraft:daylight_detector" or "minecraft:daylight_detector_inverted")
        {
            _server.SetBlockAndUpdate(x, y, z, Blocks.ByName(name.EndsWith("_inverted") ? "daylight_detector" : "daylight_detector_inverted")!, World);
            return true;
        }
        if (name.EndsWith("_comparator"))
        {
            _server.SetBlockAndUpdate(x, y, z, Toggle(block, "output_subtract_bit"), World);
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventClick, x, y, z, 0));
            return true;
        }
        if (name.EndsWith("_door") && name != "minecraft:iron_door")
        {
            var opened = Toggle(block, "open_bit");
            _server.SetBlockAndUpdate(x, y, z, opened, World);
            if (BlockPlacement.OtherHalf(block, x, y, z) is { } other && World.GetBlock(other.X, other.Y, other.Z) is { } half && half.Name == name)
                _server.SetBlockAndUpdate(other.X, other.Y, other.Z, With(half, "open_bit", opened.States["open_bit"]), World);
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventDoor, x, y, z, 0));
            return true;
        }
        if (name.Contains("trapdoor") && name != "minecraft:iron_trapdoor" || name.Contains("fence_gate"))
        {
            _server.SetBlockAndUpdate(x, y, z, Toggle(block, "open_bit"), World);
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventDoor, x, y, z, 0));
            return true;
        }
        if (name.EndsWith("_button") && block.States.TryGetValue("button_pressed_bit", out var pressed) && Convert.ToInt32(pressed) == 0)
        {
            var world = World; // the player may be in another one when it pops back
            _server.SetBlockAndUpdate(x, y, z, With(block, "button_pressed_bit", (byte)1), world);
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventClick, x, y, z, 0));
            _server.Schedule(name.Contains("stone") || name.Contains("polished_blackstone") ? 20 : 30, () =>
            {
                if (world.GetBlock(x, y, z) is { } now && now.Name == name)
                    _server.SetBlockAndUpdate(x, y, z, With(now, "button_pressed_bit", (byte)0), world);
            });
            return true;
        }
        return false;
    }

    // What a hoe or a shovel makes of the ground (Minecraft wiki). Only rooted dirt is hoed from any side, covered or not.
    private static string? Worked(string item, string ground, bool open) => ground switch
    {
        "minecraft:grass_block" or "minecraft:dirt" or "minecraft:grass_path" when open && DropRules.IsTool(item, "hoe") => "farmland",
        "minecraft:coarse_dirt" when open && DropRules.IsTool(item, "hoe") => "dirt",
        "minecraft:dirt_with_roots" when DropRules.IsTool(item, "hoe") => "dirt",
        "minecraft:grass_block" or "minecraft:dirt" or "minecraft:coarse_dirt" or "minecraft:podzol" or "minecraft:mycelium" or "minecraft:dirt_with_roots"
            when open && DropRules.IsTool(item, "shovel") => "grass_path",
        _ => null,
    };

    /// <summary>Uses the held item on the clicked block; returns true when it did something.</summary>
    private bool UseItemOn(ItemStack held, BlockType clicked, int x, int y, int z, int face)
    {
        var item = held.Type.Name.StartsWith("minecraft:") ? held.Type.Name["minecraft:".Length..] : held.Type.Name;
        var (fx, fy, fz) = FaceOffset(face);
        var world = World;
        var survival = GameMode != GameMode.Creative;
        if (DropRules.IsTool(item, "shears"))
            item = "shears"; // custom ones too
        if (UseItemOnSign(item, x, y, z))
            return true;
        if (UseItemOnMachine(item, clicked, x, y, z, face))
            return true;
        if (UseNatureItem(item, clicked, x, y, z, face) || UseSpecialItemOn(item, clicked, x, y, z, face))
            return true;

        if (Worked(item, clicked.Name, face != 0 && world.GetBlock(x, y + 1, z) is { IsAir: true }) is { } worked)
        {
            if (SpawnProtected(x, z))
            {
                ResyncAround(x, y, z);
                return true;
            }
            _server.SetBlockAndUpdate(x, y, z, Blocks.ByName(worked)!, World);
            if (clicked.Name == "minecraft:dirt_with_roots" && worked == "dirt")
                _server.DropItem(ItemStack.Of("hanging_roots")!, x + 0.5f + fx * 0.6f, y + 0.5f + fy * 0.6f, z + 0.5f + fz * 0.6f, world: World);
            _server.PlaySound(worked == "grass_path" ? "use.grass" : "use.gravel", x + 0.5, y + 0.5, z + 0.5, World);
            WearHeld(1);
            return true;
        }
        if (item == "bone_meal")
        {
            if (!_server.Grow(x, y, z, boneMeal: true, World))
                return false;
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventCropGrowth, x, y, z, 0));
            if (survival)
                Send(Inventory.ConsumeHeld());
            return true;
        }
        if (item == "flint_and_steel")
        {
            if (clicked.Name == "minecraft:tnt")
            {
                _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World);
                _server.PrimeTnt(x, y, z, world: World);
            }
            else if (clicked.Name == "minecraft:obsidian" && TryLightPortal(x + fx, y + fy, z + fz))
            {
            }
            else if (world.GetBlock(x + fx, y + fy, z + fz) is { IsAir: true } && Blocks.ByName("fire") is { } fire)
                _server.SetBlockAndUpdate(x + fx, y + fy, z + fz, fire, World);
            else
                return false;
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventFizz, x, y, z, 0));
            WearHeld(1);
            return true;
        }
        if (item == "bucket")
        {
            foreach (var (bx, by, bz) in new[] { (x, y, z), (x + fx, y + fy, z + fz) })
            {
                if (world.IsWaterlogged(bx, by, bz) && !SpawnProtected(bx, bz))
                {
                    if (_server.Events.HasPlayerBucketFill && !_server.Events.OnPlayerBucketFill(new PlayerBucketFillEvent(this, bx, by, bz, Fluids.Source("water"))))
                        return true;
                    _server.SetWaterlogged(world, bx, by, bz, false);
                    GiveBucket("water_bucket");
                    return true;
                }
                if (world.GetBlock(bx, by, bz) is { } liquid && Fluids.IsSource(liquid))
                {
                    if (Server?.Events is { HasPlayerBucketFill: true } fillEvs)
                    {
                        var fillEv = new PlayerBucketFillEvent(this, bx, by, bz, liquid);
                        if (!fillEvs.OnPlayerBucketFill(fillEv)) return true;
                    }
                    _server.SetBlockAndUpdate(bx, by, bz, Blocks.Air, World);
                    GiveBucket(liquid.Name.Contains("lava") ? "lava_bucket" : "water_bucket");
                    return true;
                }
            }
            return false;
        }
        if (item is "water_bucket" or "lava_bucket")
        {
            // Water goes into the clicked block when that can hold it (fence, stairs, slab, chest...).
            if (item == "water_bucket" && world.Dimension != 1)
                foreach (var (bx, by, bz) in new[] { (x, y, z), (x + fx, y + fy, z + fz) })
                {
                    if (world.GetBlock(bx, by, bz) is not { } holder || !Fluids.Waterloggable(holder) || world.IsWaterlogged(bx, by, bz) || SpawnProtected(bx, bz))
                        continue;
                    if (_server.Events.HasPlayerBucketEmpty && !_server.Events.OnPlayerBucketEmpty(new PlayerBucketEmptyEvent(this, bx, by, bz, item)))
                        return true;
                    _server.SetWaterlogged(world, bx, by, bz, true);
                    if (survival)
                        GiveBucket("bucket");
                    return true;
                }
            if (world.GetBlock(x + fx, y + fy, z + fz) is not { } target || BlockPhysics(target) || SpawnProtected(x + fx, z + fz))
                return false;
            if (Server?.Events is { HasPlayerBucketEmpty: true } emptyEvs)
            {
                var emptyEv = new PlayerBucketEmptyEvent(this, x + fx, y + fy, z + fz, item);
                if (!emptyEvs.OnPlayerBucketEmpty(emptyEv)) return true;
            }
            if (item == "water_bucket" && World.Dimension == 1) // water evaporates in the Nether
            {
                _server.BroadcastIn(World, Packets.LevelEvent(LevelEventFizz, x + fx, y + fy, z + fz, 0));
                if (survival)
                    GiveBucket("bucket");
                return true;
            }
            _server.SetBlockAndUpdate(x + fx, y + fy, z + fz, Fluids.Source(item == "water_bucket" ? "water" : "lava"), World);
            if (survival)
                GiveBucket("bucket");
            return true;
        }
        if (CropFor(item) is { } crop && face == 1 && world.GetBlock(x, y + 1, z) is { IsAir: true } && CanPlant(crop, clicked, x, y, z))
        {
            _server.SetBlockAndUpdate(x, y + 1, z, crop, World);
            if (survival)
                Send(Inventory.ConsumeHeld());
            return true;
        }
        return false;
    }

    /// <summary>
    /// Block an item places: its own block for block items, else the block of the same or a related name
    /// (beds, doors, signs, cauldrons, repeaters... are plain items in Bedrock, the client sends no block for them).
    /// </summary>
    internal static BlockType? PlacedBlock(ItemStack? item)
    {
        if (item is null)
            return null;
        var name = item.Type.Name.StartsWith("minecraft:") ? item.Type.Name["minecraft:".Length..] : item.Type.Name;
        if (name is "wheat" or "beetroot") // harvested items sharing the name of their crop
            return null;
        if (item.Block is { } block)
            return block;
        if (CustomItemRegistry.Get(item.Type.Name)?.GetComponent<BlockPlacerItemComponent>() is { } placer)
            return Blocks.ByName(placer.Block);
        return Blocks.ByName(name switch
        {
            "oak_sign" => "standing_sign",
            "repeater" => "unpowered_repeater",
            "comparator" => "unpowered_comparator",
            "redstone" => "redstone_wire",
            "string" => "trip_wire",
            "banner" => "standing_banner",
            "dark_oak_sign" => "darkoak_standing_sign",
            "cocoa_beans" => "cocoa",
            _ when name.EndsWith("_sign") && !name.EndsWith("hanging_sign") => name.Replace("_sign", "_standing_sign"),
            _ => name,
        });
    }

    /// <summary>Armour slot an item is worn in (0 head .. 3 feet), null if it is not armour.</summary>
    internal static int? ArmourSlot(string item)
    {
        var n = item.StartsWith("minecraft:") ? item["minecraft:".Length..] : item;
        return n switch
        {
            var s when s.EndsWith("_helmet") => 0,
            var s when s.EndsWith("_chestplate") || s is "elytra" => 1,
            var s when s.EndsWith("_leggings") => 2,
            var s when s.EndsWith("_boots") => 3,
            _ => null,
        };
    }

    // Dragonfly item/armour.go: using armour swaps it with the piece worn in its slot.
    private bool TryEquipHeld()
    {
        if (Inventory.Held is not { } held || ArmourSlot(held.Type.Name) is not { } slot)
            return false;
        var worn = Inventory.Armour[slot];
        Inventory.Armour[slot] = held;
        Inventory.Main[Inventory.SelectedSlot] = worn;
        Send(InventoryPackets.InventorySlot(InventoryPackets.WindowArmour, slot, held),
            InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, worn));
        return true;
    }

    // Seeds and other items that plant a block of another name.
    private static BlockType? CropFor(string item) => item switch
    {
        "wheat_seeds" => Blocks.ByName("wheat"),
        "carrot" => Blocks.ByName("carrots"),
        "potato" => Blocks.ByName("potatoes"),
        "beetroot_seeds" => Blocks.ByName("beetroot"),
        "pumpkin_seeds" => Blocks.ByName("pumpkin_stem"),
        "melon_seeds" => Blocks.ByName("melon_stem"),
        "sugar_cane" => Blocks.ByName("reeds"),
        _ => null,
    };

    private bool CanPlant(BlockType crop, BlockType ground, int x, int y, int z)
    {
        if (crop.Name == "minecraft:reeds")
            return ground.Name is "minecraft:grass_block" or "minecraft:dirt" or "minecraft:sand" or "minecraft:red_sand" or "minecraft:reeds"
                   && (ground.Name == "minecraft:reeds" || new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }
                       .Any(d => World.GetBlock(x + d.Item1, y, z + d.Item2) is { } b && b.Name.Contains("water")));
        return ground.Name == "minecraft:farmland";
    }

    private void GiveBucket(string name)
    {
        if (GameMode == GameMode.Creative && name == "bucket")
            return;
        Send(Inventory.ConsumeHeld());
        if (ItemStack.Of(name) is { } bucket)
        {
            var (packets, remaining) = Inventory.Add(bucket);
            Send([.. packets]);
            if (remaining > 0)
                DropFromHand(bucket);
        }
    }

    // Beds: respawn point, and at night every player in bed skips to the morning.
    private void UseBed(BlockType bed, int x, int y, int z, bool setSpawn = true)
    {
        if (Server?.Events is { HasPlayerBedEnter: true } bedEvs)
        {
            var enterEv = new PlayerBedEnterEvent(this, x, y, z);
            if (!bedEvs.OnPlayerBedEnter(enterEv)) return;
        }
        if (setSpawn)
        {
            BedSpawn = (x, y + 1, z);
            AnchorSpawn = null;
            _spawnWorld = World;
            SendMessage("§7Respawn point set.");
        }
        var time = World.Time % 24000;
        if (time is < 12542 or > 23459)
        {
            SendMessage("§7You can only sleep at night.");
            return;
        }
        _sleepingNight = World.Time / 24000;
        var players = _server.Players.Where(p => p.IsInGame && p.World == World).ToList(); // players in the Nether do not count
        if (players.All(p => p._sleepingNight == _sleepingNight))
        {
            World.Time = (World.Time / 24000 + 1) * 24000;
            if (Server?.Events is { HasPlayerSleepSkipNight: true } skipEvs) skipEvs.OnPlayerSleepSkipNight(new PlayerSleepSkipNightEvent(this));
            _server.BroadcastTime();
            _server.BroadcastMessage("§eGood morning! The night was skipped.");
        }
        else
            _server.BroadcastMessage($"§7{Name} is sleeping ({players.Count(p => p._sleepingNight == _sleepingNight)}/{players.Count}).");
        _ = bed;
    }

    private long _sleepingNight = -1;
    /// <summary>Wakes up the player if they were sleeping in bed.</summary>
    public void WakeUp()
    {
        if (_sleepingNight != -1)
        {
            _sleepingNight = -1;
            if (Server?.Events is { HasPlayerBedLeave: true } leaveEvs) leaveEvs.OnPlayerBedLeave(new PlayerBedLeaveEvent(this));
        }
    }


    internal static (int X, int Y, int Z) FaceOffset(int face) => face switch
    {
        0 => (0, -1, 0), 1 => (0, 1, 0), 2 => (0, 0, -1), 3 => (0, 0, 1), 4 => (-1, 0, 0), _ => (1, 0, 0),
    };

    private static bool BlockPhysics(BlockType block) => Entities.BlockPhysics.IsSolid(block);

    internal static BlockType With(BlockType block, string key, object value)
    {
        if (!block.States.ContainsKey(key))
            return block;
        var states = new OrderedDictionary<string, object>(block.States) { [key] = value };
        return Blocks.ByKey(new BlockType(0, block.Name, states).Key) ?? block;
    }

    private static BlockType Toggle(BlockType block, string key) =>
        block.States.TryGetValue(key, out var value) ? With(block, key, (byte)(Convert.ToInt32(value) == 0 ? 1 : 0)) : block;
}
