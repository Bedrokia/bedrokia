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

using System.Text;
using Bedrokia.Protocol;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

/// <summary>
/// What a player does with the blocks of Machines.cs: clicks, items used on them, punches, books. Ported from Dragonfly
/// (MIT) block/*.go Activate and Punch where it has the block, the rest from the Minecraft wiki.
/// </summary>
public sealed partial class BedrockConnection
{
    private (float X, float Y, float Z) _clickedAt = (0.5f, 0.5f, 0.5f); // where on the block the last click landed
    private (int X, int Y, int Z, long Tick) _punched = (0, 0, 0, -100);

    /// <summary>The charged respawn anchor this player last used, in the Nether.</summary>
    internal (int X, int Y, int Z)? AnchorSpawn { get; private set; }

    private static string Short(string name) => name.StartsWith("minecraft:") ? name["minecraft:".Length..] : name;

    private void SoundAt(int x, int y, int z, string name) => _server.PlaySound(name, x + 0.5, y + 0.5, z + 0.5, World);

    // Creative players keep what they use.
    private ItemStack TakeHeldOne()
    {
        var one = Inventory.Held!.Split(1);
        if (GameMode != GameMode.Creative)
            Send(Inventory.ConsumeHeld());
        return one;
    }

    private bool TooFar(int x, int y, int z) =>
        Math.Pow(x + 0.5 - Position.X, 2) + Math.Pow(y + 0.5 - Position.Y, 2) + Math.Pow(z + 0.5 - Position.Z, 2) > MaxReach * MaxReach;

    // The click event for the actions that come in packets of their own (a punch, a page turned).
    private bool MayInteract(int x, int y, int z, int face = 1) =>
        World.GetBlock(x, y, z) is { } block && !TooFar(x, y, z)
        && (!_server.Events.HasPlayerInteractBlock || _server.Events.OnPlayerInteractBlock(new PlayerInteractBlockEvent(this, new BlockPos(x, y, z), block, face)));

    internal void HurtByCampfire(int damage, int x, int z)
    {
        if (!_activeEffects.ContainsKey(EffectType.FireResistance))
            Damage(damage, x + 0.5, z + 0.5, source: DamageSource.Custom("campfire"), knockback: 0);
    }

    // --- Clicks ---

    /// <summary>Uses a block that is neither a container nor a door; false when it does nothing with this click.</summary>
    private bool UseMachine(BlockType block, int x, int y, int z, int face)
    {
        if (!block.Name.StartsWith("minecraft:"))
            return false;
        var name = Short(block.Name);
        var held = Inventory.Held;
        var world = World;
        switch (name)
        {
            case "beacon":
                BedrokiaServer.MachineAt(world, x, y, z);
                Inventory.BeaconPos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowBeacon, InventoryPackets.ContainerTypeBeacon, x, y, z));
                return true;
            case "cartography_table":
                Inventory.CartographyPos = (x, y, z);
                Send(OpenWindow(InventoryPackets.WindowCartography, InventoryPackets.ContainerTypeCartography, x, y, z));
                return true;
            case "bell":
                _server.RingBell(world, x, y, z);
                return true;
            case "lectern" when world.GetBlockEntity(x, y, z)?.Data.ContainsKey("book") == true:
                Send(OpenWindow(11, 25, x, y, z)); // 25: lectern; the client sends no close for it
                return true;
        }
        if (name is not ("frame" or "glow_frame" or "campfire" or "soul_campfire" or "composter" or "cake" or "respawn_anchor" or "jukebox" or "lectern"
                or "decorated_pot" or "chiseled_bookshelf" or "straw_bed") && !name.Contains("candle") && !name.EndsWith("_shelf"))
            return false;
        if (SpawnProtected(x, z))
        {
            ResyncAround(x, y, z);
            return true;
        }
        switch (name)
        {
            case "frame" or "glow_frame":
                UseFrame(block, x, y, z);
                return true;
            case "campfire" or "soul_campfire":
                return held is not null && PutOnCampfire(held, x, y, z);
            case "composter":
                var level = Convert.ToInt32(block.States["composter_fill_level"]);
                if (level == 8)
                {
                    if (_server.EmptyComposter(world, x, y, z) is { } meal)
                        _server.DropItem(meal, x + 0.5f, y + 1.1f, z + 0.5f, world: world);
                    return true;
                }
                if (level == 7)
                    _server.FinishCompost(world, x, y, z); // left at 7 by a restart
                if (held is null || BedrokiaServer.CompostChance(held.Type.Name) <= 0)
                    return level > 0;
                if (_server.Compost(world, x, y, z, held))
                    TakeHeldOne();
                return true;
            case "jukebox":
                if (_server.TakeRecord(world, x, y, z) is { } disc)
                {
                    _server.DropItem(disc, x + 0.5f, y + 1.1f, z + 0.5f, world: world);
                    return true;
                }
                if (held is null || !_server.InsertRecord(world, x, y, z, held))
                    return false;
                TakeHeldOne();
                return true;
            case "lectern":
                if (held?.Type.Name is not ("minecraft:writable_book" or "minecraft:written_book") || BedrokiaServer.MachineAt(world, x, y, z) is not { } lectern)
                    return false;
                var book = TakeHeldOne();
                lectern.Data["hasBook"] = (byte)1;
                lectern.Data["page"] = 0;
                lectern.Data["book"] = ItemNbt.Write(book);
                lectern.Data["totalPages"] = Math.Max(1, Pages(book).Count);
                _server.MachineChanged(world, x, y, z, lectern);
                SoundAt(x, y, z, "item.book.put");
                return true;
            case "decorated_pot":
                if (held is not null && _server.InsertInPot(world, x, y, z, held))
                    TakeHeldOne();
                else
                {
                    _server.Wobble(world, x, y, z, 1);
                    SoundAt(x, y, z, "block.decorated_pot.insert_fail");
                }
                return true;
            case "chiseled_bookshelf":
                return UseBookshelf(block, x, y, z, face);
            case var n when n.EndsWith("_shelf"):
                return UseShelf(block, x, y, z, face);
            case "respawn_anchor":
                return UseAnchor(block, x, y, z);
            case "straw_bed":
                UseStrawBed(block, x, y, z);
                return true;
            case "cake":
                return EatCake(block, x, y, z);
        }
        // Candles and candle cakes: an empty hand puts the flame out, else the cake is eaten.
        if (Convert.ToInt32(block.States.GetValueOrDefault("lit") ?? 0) != 0 && held is null && (!name.EndsWith("candle_cake") || _clickedAt.Y - MathF.Floor(_clickedAt.Y) > 0.5f))
        {
            _server.SetMachine(world, x, y, z, With(block, "lit", (byte)0));
            SoundAt(x, y, z, "extinguish.candle");
            return true;
        }
        return name.EndsWith("candle_cake") && held?.Type.Name is not ("minecraft:flint_and_steel" or "minecraft:fire_charge") && EatCake(block, x, y, z);
    }

    // Dragonfly block/item_frame.go.
    private void UseFrame(BlockType block, int x, int y, int z)
    {
        if (BedrokiaServer.MachineAt(World, x, y, z) is not { } frame)
            return;
        if (frame.Data.ContainsKey("Item"))
        {
            frame.Data["ItemRotation"] = (byte)((Convert.ToInt32(frame.Data.GetValueOrDefault("ItemRotation", (byte)0)) + 1) % 8);
            SoundAt(x, y, z, "block.itemframe.rotate_item");
        }
        else if (Inventory.Held is not null)
        {
            var item = TakeHeldOne();
            frame.Data["Item"] = ItemNbt.Write(item);
            frame.Data["ItemRotation"] = (byte)0;
            if (item.Type.Name == "minecraft:filled_map")
                _server.SetBlockAndUpdate(x, y, z, With(block, "item_frame_map_bit", (byte)1), World);
            SoundAt(x, y, z, "block.itemframe.add_item");
        }
        else
            return;
        _server.MachineChanged(World, x, y, z, frame);
    }

    private bool PutOnCampfire(ItemStack held, int x, int y, int z)
    {
        if (Smelting.Result("Smoker", held) is null || World.IsWaterlogged(x, y, z) || BedrokiaServer.MachineAt(World, x, y, z) is not { } fire)
            return false;
        for (var i = 1; i <= 4; i++)
        {
            if (fire.Data.ContainsKey("Item" + i))
                continue;
            fire.Data["Item" + i] = ItemNbt.Write(TakeHeldOne());
            fire.Data["ItemTime" + i] = BedrokiaServer.CampfireCookTicks;
            SoundAt(x, y, z, "block.itemframe.add_item");
            _server.MachineChanged(World, x, y, z, fire);
            return true;
        }
        return true;
    }

    private bool EatCake(BlockType block, int x, int y, int z)
    {
        var plain = block.Name == "minecraft:cake";
        var bites = plain ? Convert.ToInt32(block.States["bite_counter"]) : 0;
        if (plain && bites == 0 && Inventory.Held?.Type.Name is { } candle && candle.EndsWith("candle") && Blocks.ByName(Short(candle) + "_cake") is { } topped)
        {
            TakeHeldOne();
            _server.SetMachine(World, x, y, z, With(topped, "lit", (byte)0));
            SoundAt(x, y, z, "cake.add_candle");
            return true;
        }
        if (Food >= MaxFood && GameMode != GameMode.Creative)
            return false;
        if (!plain && ItemStack.Of(Short(block.Name)[..^"_cake".Length]) is { } dropped)
            _server.DropItem(dropped, x + 0.5f, y + 0.6f, z + 0.5f, world: World);
        AddFood(2, 0.4f);
        SoundAt(x, y, z, "random.burp");
        _server.SetMachine(World, x, y, z, bites >= 6 ? Blocks.Air : With(Blocks.ByName("cake")!, "bite_counter", bites + 1));
        return true;
    }

    private bool UseAnchor(BlockType block, int x, int y, int z)
    {
        if (Inventory.Held?.Type.Name == "minecraft:glowstone" && _server.ChargeAnchor(World, x, y, z))
        {
            TakeHeldOne();
            return true;
        }
        if (Convert.ToInt32(block.States["respawn_anchor_charge"]) == 0)
            return false;
        if (World.Dimension == 1)
        {
            AnchorSpawn = (x, y, z);
            _spawnWorld = World;
            BedSpawn = null;
            SendMessage("§7Respawn point set.");
            SoundAt(x, y, z, "respawn_anchor.set_spawn");
            return true;
        }
        _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World); // as beds in the Nether
        _server.Explode(x + 0.5, y + 0.5, z + 0.5, 5, World);
        return true;
    }

    /// <summary>Where the player comes back when their anchor still has a charge, which it loses.</summary>
    private (float X, float Y, float Z)? AnchorRespawn()
    {
        if (AnchorSpawn is not var (x, y, z))
            return null;
        var nether = SpawnWorld;
        if (nether?.GetBlock(x, y, z) is not { Name: "minecraft:respawn_anchor" } anchor || Convert.ToInt32(anchor.States["respawn_anchor_charge"]) is var charge && charge == 0)
        {
            // ponytail: an anchor nobody is near is not loaded and counts as lost; load its chunk first if players complain.
            AnchorSpawn = null;
            SendMessage("§7Your respawn anchor was out of charges, missing or obstructed.");
            return null;
        }
        _server.SetMachine(nether, x, y, z, With(anchor, "respawn_anchor_charge", charge - 1));
        _server.PlaySound("respawn_anchor.deplete", x + 0.5, y + 0.5, z + 0.5, nether);
        foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1), (0, 1, 0) })
            if (!Entities.BlockPhysics.IsSolid(nether.GetBlock(x + dx, y + dy, z + dz)) && !Entities.BlockPhysics.IsSolid(nether.GetBlock(x + dx, y + dy + 1, z + dz))
                && Entities.BlockPhysics.IsSolid(nether.GetBlock(x + dx, y + dy - 1, z + dz)))
                return (x + dx + 0.5f, y + dy, z + dz + 0.5f);
        return (x + 0.5f, y + 1, z + 0.5f);
    }

    private bool UseBookshelf(BlockType block, int x, int y, int z, int face)
    {
        // The front, and where on it: three books a row, the upper row first, from the left of who looks at it.
        var direction = Convert.ToInt32(block.States["direction"]);
        if (face != direction switch { 0 => 3, 1 => 4, 2 => 2, _ => 5 } || BedrokiaServer.MachineAt(World, x, y, z) is not { Items: { } books } shelf)
            return false;
        float fx = _clickedAt.X - MathF.Floor(_clickedAt.X), fz = _clickedAt.Z - MathF.Floor(_clickedAt.Z);
        var across = direction switch { 0 => fx, 1 => fz, 2 => 1 - fx, _ => 1 - fz };
        var slot = Math.Clamp((int)(across * 3), 0, 2) + (_clickedAt.Y - MathF.Floor(_clickedAt.Y) >= 0.5f ? 0 : 3);
        if (books[slot] is { } book)
        {
            books[slot] = null;
            GiveItem(book);
            SoundAt(x, y, z, book.Type.Name == "minecraft:enchanted_book" ? "pickup_enchanted.chiseled_bookshelf" : "pickup.chiseled_bookshelf");
        }
        else if (Inventory.Held is { } held && BlockEntity.Accepts("ChiseledBookshelf", slot, held))
        {
            books[slot] = TakeHeldOne();
            SoundAt(x, y, z, held.Type.Name == "minecraft:enchanted_book" ? "insert_enchanted.chiseled_bookshelf" : "insert.chiseled_bookshelf");
        }
        else
            return false;
        _server.ContainerChanged(World, x, y, z);
        return true;
    }

    // Three places in front: the stack in hand and the one there change places. Under power the last three slots of the hotbar do.
    // ponytail: powered shelves side by side do not join (powered_shelf_type stays 0): the client's numbers for it are not documented.
    private bool UseShelf(BlockType block, int x, int y, int z, int face)
    {
        var front = block.States["minecraft:cardinal_direction"] switch { "north" => 2, "south" => 3, "west" => 4, _ => 5 };
        if (face != front || BedrokiaServer.MachineAt(World, x, y, z) is not { Items: { } shown })
            return false;
        float fx = _clickedAt.X - MathF.Floor(_clickedAt.X), fz = _clickedAt.Z - MathF.Floor(_clickedAt.Z);
        var place = Math.Clamp((int)(front switch { 3 => fx, 4 => fz, 2 => 1 - fx, _ => 1 - fz } * 3), 0, 2);
        var powered = Convert.ToInt32(block.States["powered_bit"]) != 0;
        var changes = powered ? new[] { (0, 6), (1, 7), (2, 8) } : [(place, Inventory.SelectedSlot)];
        if (changes.All(c => shown[c.Item1] is null && Inventory.Main[c.Item2] is null))
            return false;
        SoundAt(x, y, z, powered ? "block.shelf.multi_swap" : shown[place] is null ? "block.shelf.place_item" : "block.shelf.single_swap");
        foreach (var (from, slot) in changes)
        {
            (shown[from], Inventory.Main[slot]) = (Inventory.Main[slot], shown[from]);
            Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, slot, Inventory.Main[slot]));
        }
        _server.ContainerChanged(World, x, y, z);
        return true;
    }

    // Dragonfly block/straw_bed.go: one night, no respawn point, and it falls apart; elsewhere than the overworld at once.
    private void UseStrawBed(BlockType bed, int x, int y, int z)
    {
        if (World.Dimension == 0)
        {
            var before = _sleepingNight;
            UseBed(bed, x, y, z, setSpawn: false);
            if (_sleepingNight == before)
                return; // not the time to sleep
        }
        if (StrawHalf(bed, x, y, z) is var (ox, oy, oz))
            _server.SetBlockAndUpdate(ox, oy, oz, Blocks.Air, World);
        _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World);
        SoundAt(x, y, z, "block.straw_bed.break_leave");
    }

    // The other half of a straw bed, whichever way its direction was written when it was placed.
    private (int X, int Y, int Z)? StrawHalf(BlockType bed, int x, int y, int z)
    {
        if (bed.Name != "minecraft:straw_bed")
            return null;
        var (dx, dz) = bed.States["minecraft:cardinal_direction"] switch { "north" => (0, -1), "south" => (0, 1), "west" => (-1, 0), _ => (1, 0) };
        var head = Convert.ToInt32(bed.States["head_piece_bit"]);
        var first = head != 0 ? 1 : -1;
        foreach (var side in new[] { first, -first })
            if (World.GetBlock(x + dx * side, y, z + dz * side) is { Name: "minecraft:straw_bed" } other && Convert.ToInt32(other.States["head_piece_bit"]) != head
                && Equals(other.States["minecraft:cardinal_direction"], bed.States["minecraft:cardinal_direction"]))
                return (x + dx * side, y, z + dz * side);
        return null;
    }

    // --- Items used on them ---

    /// <summary>Items that act on these blocks (also when sneaking); true when used.</summary>
    private bool UseItemOnMachine(string item, BlockType clicked, int x, int y, int z, int face)
    {
        var name = Short(clicked.Name);
        if (item == "armor_stand")
        {
            var (fx, fy, fz) = FaceOffset(face);
            int ax = x + fx, ay = y + fy, az = z + fz;
            if (face == 0 || SpawnProtected(ax, az) || TooFar(ax, ay, az) || World.GetBlock(ax, ay, az) is not { } space || BlockPhysics(space)
                || World.GetBlock(ax, ay + 1, az) is not { } above || BlockPhysics(above))
                return true;
            _server.Decorations.Place(World, ax + 0.5, ay, az + 0.5, MathF.Round((Yaw + 180) / 45) * 45 % 360);
            TakeHeldOne();
            return true;
        }
        var acts = item is "flint_and_steel" or "fire_charge" && (name.EndsWith("campfire") || name.Contains("candle"))
                   || DropRules.IsTool(item, "shovel") && name.EndsWith("campfire")
                   || name == "cauldron" && (item is "bucket" or "glass_bottle" or "potion" || item.EndsWith("_bucket") || item.StartsWith("leather_") || item == "banner" || item.EndsWith("shulker_box"))
                   || item is "shears" or "glass_bottle" && name is "bee_nest" or "beehive"
                   || item == "compass" && name == "lodestone";
        if (!acts)
            return false;
        if (SpawnProtected(x, z))
        {
            ResyncAround(x, y, z);
            return true;
        }
        if (name == "cauldron")
            return UseCauldron(item, clicked, x, y, z);
        if (item == "compass")
        {
            var compass = TakeHeldOne();
            var nbt = compass.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(compass.Nbt);
            nbt["trackingHandle"] = _server.TrackLodestone(World, x, y, z); // tag of the Minecraft wiki, Bedrock item format
            GiveItem(new ItemStack(ItemStack.Of("lodestone_compass")!.Type, 1, 0, 0, nbt));
            SoundAt(x, y, z, "lodestone_compass.link_compass_to_lodestone");
            return true;
        }
        if (name is "bee_nest" or "beehive")
        {
            if (_server.Harvest(World, x, y, z, item) is not { } harvest)
                return item == "shears";
            if (item == "shears")
            {
                WearHeld(1);
                _server.DropItem(harvest, x + 0.5f, y + 0.5f, z + 0.5f, world: World);
            }
            else
            {
                TakeHeldOne();
                GiveItem(harvest);
            }
            return true;
        }
        if (DropRules.IsTool(item, "shovel"))
        {
            if (Convert.ToInt32(clicked.States["extinguished"]) != 0)
                return false;
            _server.LightCampfire(World, x, y, z, clicked, false);
            WearHeld(1);
            return true;
        }
        if (!_server.Light(World, x, y, z))
            return true; // burning already: no fire beside it
        if (item == "fire_charge")
            TakeHeldOne();
        else
            WearHeld(1);
        return true;
    }

    // Bedrock cauldrons hold 6 levels: a bucket fills or empties them, a bottle is 2 (Minecraft wiki).
    // ponytail: no dyed water and no potions, their block entity data is in no source we may trust.
    private bool UseCauldron(string item, BlockType cauldron, int x, int y, int z)
    {
        var level = Convert.ToInt32(cauldron.States["fill_level"]);
        var liquid = level == 0 ? "" : (string)cauldron.States["cauldron_liquid"];
        void Fill(string what, int to, string sound)
        {
            _server.SetMachine(World, x, y, z, With(With(cauldron, "cauldron_liquid", to == 0 ? "water" : what), "fill_level", to));
            SoundAt(x, y, z, sound);
        }
        switch (item)
        {
            case "bucket":
                if (level < 6)
                    return true;
                if (_server.Events.HasPlayerBucketFill && !_server.Events.OnPlayerBucketFill(new PlayerBucketFillEvent(this, x, y, z, cauldron)))
                    return true;
                Fill(liquid, 0, "bucket.fill_" + liquid);
                GiveBucket(liquid + "_bucket");
                return true;
            case "water_bucket" or "lava_bucket" or "powder_snow_bucket":
                var poured = item[..^"_bucket".Length];
                if (level == 6 && liquid == poured)
                    return true;
                if (_server.Events.HasPlayerBucketEmpty && !_server.Events.OnPlayerBucketEmpty(new PlayerBucketEmptyEvent(this, x, y, z, item)))
                    return true;
                if (level > 0 && liquid != poured)
                    Fill("water", 0, "random.fizz"); // the two do not mix: both are lost
                else
                    Fill(poured, 6, "bucket.empty_" + poured);
                GiveBucket("bucket");
                return true;
            case "glass_bottle":
                if (liquid != "water" || level < 2)
                    return true;
                Fill("water", level - 2, "cauldron.takewater");
                GiveBucket("potion"); // meta 0: water bottle
                return true;
            case "potion":
                if (Inventory.Held!.Meta != 0 || liquid is not ("" or "water") || level == 6)
                    return Inventory.Held!.Meta == 0;
                Fill("water", Math.Min(6, level + 2), "cauldron.fillwater");
                TakeHeldOne();
                if (GameMode != GameMode.Creative && ItemStack.Of("glass_bottle") is { } bottle)
                    GiveItem(bottle);
                return true;
        }
        if (item.EndsWith("_bucket"))
            return true; // fish and milk do nothing here
        if (liquid != "water" || Inventory.Held is not { } held)
            return false;
        if (item.StartsWith("leather_") && held.Nbt?.ContainsKey("customColor") == true)
        {
            var nbt = new OrderedDictionary<string, object>(held.Nbt);
            nbt.Remove("customColor");
            SetHeld(new ItemStack(held.Type, held.Count, held.Meta, held.BlockRuntimeId, nbt.Count > 0 ? nbt : null));
            Fill("water", level - 1, "cauldron.cleanarmor");
            return true;
        }
        if (item == "banner" && held.Nbt?.GetValueOrDefault("Patterns") is NbtList { Values.Count: > 0 } patterns)
        {
            var nbt = new OrderedDictionary<string, object>(held.Nbt);
            if (patterns.Values.Count > 1)
                nbt["Patterns"] = new NbtList(patterns.ElementType, [.. patterns.Values.SkipLast(1)]);
            else
                nbt.Remove("Patterns");
            TakeHeldOne();
            GiveItem(new ItemStack(held.Type, 1, held.Meta, held.BlockRuntimeId, nbt.Count > 0 ? nbt : null));
            Fill("water", level - 1, "cauldron.cleanbanner");
            return true;
        }
        if (item.EndsWith("_shulker_box") && item != "undyed_shulker_box" && ItemStack.Of("undyed_shulker_box") is { } plain)
        {
            SetHeld(new ItemStack(plain.Type, held.Count, 0, plain.BlockRuntimeId, held.Nbt));
            Fill("water", level - 1, "cauldron.cleanshulkerbox");
            return true;
        }
        return false;
    }

    // --- Punches ---

    /// <summary>A punch takes the item of a frame and the book of a lectern (Dragonfly Punch) instead of breaking them.</summary>
    private bool PunchMachine(int x, int y, int z, int face)
    {
        if (World.GetBlockEntity(x, y, z) is not { Id: "ItemFrame" or "GlowItemFrame" or "Lectern" } entity)
            return false;
        var key = entity.Id == "Lectern" ? "book" : "Item";
        if (ItemNbt.Read(entity.Data.GetValueOrDefault(key)) is not { } item)
            return false;
        _punched = (x, y, z, _server.CurrentTick);
        if (SpawnProtected(x, z) || !MayInteract(x, y, z, face))
        {
            ResyncAround(x, y, z);
            return true;
        }
        entity.Data.Remove(key);
        if (key == "book")
        {
            entity.Data["hasBook"] = (byte)0;
            entity.Data["page"] = 0;
            entity.Data.Remove("totalPages");
        }
        else
        {
            entity.Data["ItemRotation"] = (byte)0;
            if (item.Type.Name == "minecraft:filled_map" && World.GetBlock(x, y, z) is { } frame)
                _server.SetBlockAndUpdate(x, y, z, With(frame, "item_frame_map_bit", (byte)0), World);
            SoundAt(x, y, z, "block.itemframe.remove_item");
        }
        if (key == "book" || GameMode != GameMode.Creative)
            _server.DropItem(item, x + 0.5f, y + (key == "book" ? 1.1f : 0.5f), z + 0.5f, world: World);
        _server.MachineChanged(World, x, y, z, entity);
        return true;
    }

    // The client breaks a frame at once after its punch (creative): that one only took the item.
    private bool JustPunched(int x, int y, int z)
    {
        if ((_punched.X, _punched.Y, _punched.Z) != (x, y, z) || _server.CurrentTick - _punched.Tick > 5)
            return false;
        ResyncAround(x, y, z);
        return true;
    }

    // --- Books (Dragonfly session/handler_book_edit.go) ---

    private const int MaxPages = 50, MaxPageBytes = 256;

    private static List<string> Pages(ItemStack book) =>
        book.Nbt?.GetValueOrDefault("pages") is NbtList list
            ? [.. list.Values.OfType<OrderedDictionary<string, object>>().Select(p => p.GetValueOrDefault("text") as string ?? "")] : [];

    private static ItemStack WithPages(ItemStack book, List<string> pages, string? type = null, string? title = null, string? author = null)
    {
        var nbt = book.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(book.Nbt);
        nbt["pages"] = new NbtList(10, [.. pages.Select(object (text) => new OrderedDictionary<string, object> { ["text"] = text })]);
        if (title is not null)
            (nbt["title"], nbt["author"], nbt["generation"]) = (title, author!, (byte)0);
        return new ItemStack(type is null ? book.Type : ItemStack.Of(type)!.Type, book.Count, book.Meta, 0, nbt);
    }

    private void OnBookEdit(ref BedrockReader reader)
    {
        var slot = reader.VarInt32();
        var action = reader.VarUInt32();
        int page = 0, second = 0;
        string text = "", title = "";
        switch (action)
        {
            case 0 or 1:
                page = reader.VarInt32();
                text = reader.String();
                reader.String(); // photo
                break;
            case 2:
                page = reader.VarInt32();
                break;
            case 3:
                (page, second) = (reader.VarInt32(), reader.VarInt32());
                break;
            case 4:
                title = reader.String();
                reader.String(); // author: the player's own name is used
                reader.String(); // xuid
                break;
            default:
                return;
        }
        if (slot is < 0 or > 35 || Inventory.Main[slot] is not { Type.Name: "minecraft:writable_book" } book || page is < 0 or >= MaxPages || second is < 0 or >= MaxPages
            || Encoding.UTF8.GetByteCount(text) > MaxPageBytes || title.Length > 32)
            return;
        if (_server.Events.HasBookEdit)
        {
            var ev = new BookEditEvent(this, slot, action switch { 0 => "replace", 1 => "add", 2 => "delete", 3 => "swap", _ => "sign" }, page, action == 4 ? title : text);
            if (!_server.Events.OnBookEdit(ev))
            {
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, slot, book));
                return;
            }
            if (action == 4)
                title = ev.Text;
            else
                text = ev.Text;
        }
        var pages = Pages(book);
        switch (action)
        {
            case 0:
            case 1 when page >= pages.Count && page <= pages.Count + 2:
                while (pages.Count <= page)
                    pages.Add("");
                pages[page] = text;
                break;
            case 1:
                if (page >= pages.Count || pages.Count >= MaxPages)
                    return;
                pages.Insert(page, text);
                break;
            case 2:
                if (page >= pages.Count)
                    return; // the client may be a page or two ahead
                pages.RemoveAt(page);
                break;
            case 3:
                if (page >= pages.Count || second >= pages.Count)
                    return;
                (pages[page], pages[second]) = (pages[second], pages[page]);
                break;
        }
        var edited = action == 4 ? WithPages(book, pages, "written_book", title, Name) : WithPages(book, pages);
        Inventory.Main[slot] = edited;
        Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, slot, edited));
    }

    // A page turned on a lectern (Dragonfly session/handler_lectern_update.go), with its short redstone pulse.
    private void OnLecternUpdate(ref BedrockReader reader)
    {
        int page = reader.Byte();
        reader.Byte(); // number of pages: the server knows
        int x = reader.VarInt32(), y = reader.VarInt32(), z = reader.VarInt32();
        var world = World;
        if (world.GetBlockEntity(x, y, z) is not { Id: "Lectern" } lectern || !lectern.Data.ContainsKey("book")
            || page >= Convert.ToInt32(lectern.Data.GetValueOrDefault("totalPages", 1)) || page == Convert.ToInt32(lectern.Data.GetValueOrDefault("page", 0))
            || !MayInteract(x, y, z))
            return;
        lectern.Data["page"] = page;
        SoundAt(x, y, z, "item.book.page_turn");
        _server.SetBlockAndUpdate(x, y, z, With(world.GetBlock(x, y, z)!, "powered_bit", (byte)1), world);
        _server.MachineChanged(world, x, y, z, lectern);
        _server.Schedule(2, () =>
        {
            if (world.GetBlock(x, y, z) is { Name: "minecraft:lectern" } pressed)
                _server.SetBlockAndUpdate(x, y, z, With(pressed, "powered_bit", (byte)0), world);
        });
    }

    // --- Crafter and lodestone packets (gophertunnel, MIT) ---

    private const uint ToggleCrafterSlotId = 306, PositionTrackingRequestId = 154;

    private void OnToggleCrafterSlot(ref BedrockReader reader)
    {
        int x = reader.Int32(), y = reader.Int32(), z = reader.Int32();
        var slot = reader.Byte();
        var disabled = reader.Bool();
        if (OpenContainerAt == (x, y, z) && Inventory.OpenContainer?.Kind == "Crafter")
            _server.ToggleCrafterSlot(World, x, y, z, slot, disabled);
    }

    private void OnPositionTrackingRequest(ref BedrockReader reader)
    {
        reader.Byte(); // action: only "query" exists
        Send(_server.LodestonePacket(reader.VarInt32()));
    }
}
