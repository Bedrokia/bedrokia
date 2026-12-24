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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

/// <summary>What a player does by hand to living blocks: picking berries, planting what grows under another name.</summary>
public sealed partial class BedrockConnection
{
    /// <summary>A click on a living block (the interact event has passed); false when the click does nothing to it.</summary>
    private bool UseNatureBlock(BlockType block, int x, int y, int z)
    {
        if (!block.Name.StartsWith("minecraft:") || SpawnProtected(x, z))
            return false;
        switch (block.Name["minecraft:".Length..])
        {
            case "sweet_berry_bush" when Convert.ToInt32(block.States["growth"]) is var growth and >= 2:
                if (growth == 2 && Inventory.Held?.Type.Name == "minecraft:bone_meal")
                    return false; // vanilla: it finishes growing first
                _server.SetBlockAndUpdate(x, y, z, block.WithState("growth", 1), World);
                Pick("sweet_berries", growth == 2 ? Random.Shared.Next(1, 3) : Random.Shared.Next(2, 4), "block.sweet_berry_bush.pick", x, y, z);
                return true;
            case "cave_vines_body_with_berries" or "cave_vines_head_with_berries":
                _server.SetBlockAndUpdate(x, y, z, Blocks.Get("cave_vines", ("growing_plant_age", block.States["growing_plant_age"])), World);
                Pick("glow_berries", 1, "pick_berries.cave_vines", x, y, z);
                return true;
            case "dragon_egg":
                return _server.TeleportDragonEgg(World, x, y, z);
        }
        return false;
    }

    private void Pick(string item, int count, string sound, int x, int y, int z)
    {
        _server.DropItem(ItemStack.Of(item, count)!, x + 0.5f, y + 0.5f, z + 0.5f, world: World);
        _server.PlaySound(sound, x + 0.5, y + 0.5, z + 0.5, World);
    }

    /// <summary>The held item used on a block; true when it was used, or refused in a way the client must be told.</summary>
    private bool UseNatureItem(string item, BlockType clicked, int x, int y, int z, int face)
    {
        var (fx, fy, fz) = FaceOffset(face);
        var name = clicked.Name.StartsWith("minecraft:") ? clicked.Name["minecraft:".Length..] : clicked.Name;
        // Where the block goes: in place of a plant that gives way, else against the clicked face.
        var (px, py, pz) = IsReplaceable(clicked) && !clicked.IsAir && !Fluids.IsLiquid(clicked) ? (x, y, z) : (x + fx, y + fy, z + fz);
        var there = World.GetBlock(px, py, pz);
        var below = World.GetBlock(px, py - 1, pz);
        var ground = below is null ? "" : below.Name.Replace("minecraft:", "");
        if (item == "honeycomb" || DropRules.IsTool(item, "axe"))
            return !SpawnProtected(x, z) && TreatCopper(name, wax: item == "honeycomb", x, y, z);
        switch (item)
        {
            case "bucket" when name == "powder_snow" && !SpawnProtected(x, z):
                if (_server.Events.HasPlayerBucketFill && !_server.Events.OnPlayerBucketFill(new PlayerBucketFillEvent(this, x, y, z, clicked)))
                    return true;
                _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World);
                _server.PlaySound("bucket.fill_powder_snow", x + 0.5, y + 0.5, z + 0.5, World);
                GiveBucket("powder_snow_bucket");
                return true;
            case "sweet_berries": // food: eaten when it cannot be planted
                return face == 1 && IsReplaceable(there) && !Fluids.IsLiquid(there) && (BerryGround(ground) || ground == "farmland")
                       && Plant(px, py, pz, Blocks.Get("sweet_berry_bush", ("growth", 0)));
            case "glow_berries":
                var holder = World.GetBlock(px, py + 1, pz);
                var onVine = holder?.Name.StartsWith("minecraft:cave_vines") == true;
                if (there is not { IsAir: true } || !onVine && !Entities.BlockPhysics.IsSolid(holder)
                    || !Plant(px, py, pz, BedrokiaServer.CaveVine(true, false, Random.Shared.Next(25))))
                    return false;
                if (onVine && holder!.Name.EndsWith("head_with_berries")) // no longer the lowest one
                    _server.SetBlockAndUpdate(px, py + 1, pz, BedrokiaServer.CaveVine(false, true, Convert.ToInt32(holder.States["growing_plant_age"])), World);
                return true;
            case "torchflower_seeds":
                return Planted(name == "farmland" && face == 1 && there is { IsAir: true }, px, py, pz, Blocks.Get("torchflower_crop", ("growth", 0)));
            case "pitcher_pod":
                return Planted(name == "farmland" && face == 1 && there is { IsAir: true }, px, py, pz, Blocks.Get("pitcher_crop", ("growth", 0), ("upper_block_bit", 0)));
            case "cocoa_beans":
                // Its direction is the side of the log: 0 south, 1 west, 2 north, 3 east.
                return Planted(face >= 2 && name.EndsWith("jungle_log") | name.EndsWith("jungle_wood") && there is { IsAir: true }, px, py, pz,
                    Blocks.Get("cocoa", ("age", 0), ("direction", face switch { 2 => 0, 3 => 2, 4 => 3, _ => 1 })));
            case "kelp":
                if (!Planted(there is not null && there.Name.EndsWith("water") && Fluids.Depth(there) is 0 or >= 8 && (ground == "kelp" || Entities.BlockPhysics.IsSolid(below) && ground != "magma"),
                        px, py, pz, Blocks.Get("kelp", ("kelp_age", Random.Shared.Next(25)))))
                    return false;
                if (World.GetBlock(px, py, pz)?.Name == "minecraft:kelp" && !World.IsWaterlogged(px, py, pz))
                    _server.SetWaterlogged(World, px, py, pz, true);
                return true;
            case "bamboo":
                if (face == 1 && name is "bamboo" or "bamboo_sapling")
                {
                    if (World.GetBlock(x, y + 1, z) is not { IsAir: true })
                        return Planted(false, x, y + 1, z, clicked);
                    if (name == "bamboo_sapling" && Plant(x, y + 1, z, BedrokiaServer.Bamboo(false, "small_leaves")))
                        _server.SetBlockAndUpdate(x, y, z, BedrokiaServer.Bamboo(false, "no_leaves"), World);
                    else if (name == "bamboo" && MayPlace(x, y + 1, z, clicked) && _server.GrowBamboo(World, x, y, z, 1, int.MaxValue))
                        Consume(x, y + 1, z);
                    else
                        ResyncAround(x, y + 1, z);
                    return true;
                }
                return Planted(IsReplaceable(there) && !Fluids.IsLiquid(there) && (BerryGround(ground) || ground is "sand" or "red_sand" or "gravel"
                    or "suspicious_sand" or "suspicious_gravel"), px, py, pz, Blocks.Get("bamboo_sapling", ("age_bit", 0)));
        }
        return false;
    }

    // Honeycomb waxes copper; an axe takes the wax off, else one stage of rust. The events are gophertunnel's (MIT) WaxOn, WaxOff and Scrape.
    private bool TreatCopper(string name, bool wax, int x, int y, int z)
    {
        const int waxOn = 2030, waxOff = 2031, scrape = 2032;
        if (BedrokiaServer.CopperOf(name) is not { } copper || (wax ? copper.Waxed : !copper.Waxed && copper.Stage == 0)
            || !_server.ChangeCopper(World, x, y, z, wax || copper.Waxed ? copper.Stage : copper.Stage - 1, wax))
            return false;
        _server.BroadcastIn(World, Packets.LevelEvent(wax ? waxOn : copper.Waxed ? waxOff : scrape, x, y, z, 0));
        if (!wax)
            WearHeld(1);
        else if (GameMode != GameMode.Creative)
            Send(Inventory.ConsumeHeld());
        return true;
    }

    private static bool BerryGround(string name) => name is "grass_block" or "dirt" or "coarse_dirt" or "dirt_with_roots" or "podzol" or "mycelium"
        or "moss_block" or "pale_moss_block" or "mud" or "muddy_mangrove_roots";

    // For the items the client would place anywhere by itself: refused, its prediction is undone. Always handled.
    private bool Planted(bool fits, int x, int y, int z, BlockType block)
    {
        if (!fits)
            ResyncAround(x, y, z);
        else
            Plant(x, y, z, block);
        return true;
    }

    /// <summary>May this player put <paramref name="block"/> there (reach, protected spawn, plugins)?</summary>
    private bool MayPlace(int x, int y, int z, BlockType block)
    {
        double dx = x + 0.5 - Position.X, dy = y + 0.5 - (Position.Y - EyeHeight / 2), dz = z + 0.5 - Position.Z;
        return y is >= Chunk.MinY and <= Chunk.MaxY && dx * dx + dy * dy + dz * dz <= MaxReach * MaxReach && !SpawnProtected(x, z)
               && _server.Events.OnPlace(new BlockEvent(this, x, y, z, block));
    }

    // Plants a block like any placed block: the plugins' place event first, one item used up in survival.
    private bool Plant(int x, int y, int z, BlockType block)
    {
        if (!MayPlace(x, y, z, block))
        {
            ResyncAround(x, y, z);
            if (Inventory.Held is { } held)
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, held));
            return false;
        }
        _server.SetBlockAndUpdate(x, y, z, block, World);
        Consume(x, y, z);
        return true;
    }

    private void Consume(int x, int y, int z)
    {
        if (World.GetBlock(x, y, z) is { } placed)
            _server.BroadcastInExcept(World, this, LevelSound("place", x + 0.5f, y + 0.5f, z + 0.5f, unchecked((int)placed.NetworkId)));
        if (GameMode != GameMode.Creative)
            Send(Inventory.ConsumeHeld());
    }
}
