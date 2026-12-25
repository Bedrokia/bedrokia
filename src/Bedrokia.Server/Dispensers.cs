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

using System.Numerics;
using Bedrokia.Protocol;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>Dispensers and droppers: what each item does when a redstone signal fires them (vanilla rules).</summary>
public sealed partial class BedrokiaServer
{
    /// <summary>A dispenser or dropper got powered (4 ticks ago, as vanilla): it shoots or drops once.</summary>
    internal void OnRedstoneActivated(World world, int x, int y, int z, BlockType block)
    {
        if (world.GetBlockEntity(x, y, z)?.Items is not { } items)
            return;
        if (block.Name == "minecraft:crafter")
        {
            RunCrafter(world, x, y, z, block, world.GetBlockEntity(x, y, z)!);
            return;
        }
        var filled = Enumerable.Range(0, items.Size).Where(slot => items[slot] is not null).ToList();
        if (filled.Count == 0)
        {
            BroadcastIn(world, Packets.LevelEvent(1001, x, y, z, 0)); // empty click
            return;
        }
        var chosen = filled[_blockRandom.Next(filled.Count)];
        var stack = items[chosen]!;
        var facing = Convert.ToInt32(block.States.GetValueOrDefault("facing_direction", 3));
        var (dx, dy, dz) = BedrockConnection.FaceOffset(facing);
        var front = (X: x + dx, Y: y + dy, Z: z + dz);
        var dropper = block.Name == "minecraft:dropper";

        if (dropper && (world.ContainerItems(front.X, front.Y, front.Z) is not null
            || world.GetBlock(front.X, front.Y, front.Z)?.Name is "minecraft:composter" or "minecraft:jukebox" or "minecraft:decorated_pot"))
        {
            MoveOne(world, items, chosen, stack, (x, y, z), front, fromAbove: facing == 0);
            return;
        }
        var velocity = new Vector3(dx, dy + 0.1f, dz);
        var one = stack.Split(1);
        if (Events.HasBlockDispense)
        {
            var ev = new BlockDispenseEvent(new BlockPos(x, y, z), one, velocity);
            if (!Events.OnBlockDispense(ev))
                return;
            (one, velocity) = (ev.Item, ev.Velocity);
        }
        var left = dropper ? null : UseFromDispenser(world, one, front, facing, new BlockPos(x, y, z), velocity);
        if (left is { Used: false })
            return; // the item cannot be used here now: it stays (vanilla empty click)
        if (left is null && Config.DroppedItemsPerChunk is > 0 and var most && world.DroppedItems.InChunk(front.X >> 4, front.Z >> 4)?.Count >= most)
            return; // it stays: a machine must not cover the ground with items
        TakeOne(items, chosen);
        if (left is null)
            DropItem(one, x + 0.5f + dx * 0.7f, y + 0.4f + dy * 0.7f, z + 0.5f + dz * 0.7f,
                (dx * 0.25f + Spread(), dy * 0.25f + 0.1f + Spread(), dz * 0.25f + Spread()), world: world);
        else if (left.Value.Back is { } back)
        {
            if (items[chosen] is null)
                items[chosen] = back;
            else if (items.Add(back).Remaining > 0)
                DropItem(back, front.X + 0.5f, front.Y + 0.5f, front.Z + 0.5f, world: world);
        }
        BroadcastIn(world, Packets.LevelEvent(1000, x, y, z, 0)); // click
        ContainerChanged(world, x, y, z);

        float Spread() => (float)(_blockRandom.NextDouble() - 0.5) * 0.05f;
    }

    // Null: nothing special, the item is thrown out. Used false: it stays in the dispenser. Back: what takes its place.
    private (bool Used, ItemStack? Back)? UseFromDispenser(World world, ItemStack item, (int X, int Y, int Z) front, int facing, BlockPos at, Vector3 velocity)
    {
        var name = item.Type.Name.StartsWith("minecraft:") ? item.Type.Name["minecraft:".Length..] : item.Type.Name;
        var (x, y, z) = front;
        var there = world.GetBlock(x, y, z);
        var muzzle = new Vector3(at.X + 0.5f, at.Y + 0.5f, at.Z + 0.5f) + new Vector3(x - at.X, y - at.Y, z - at.Z) * 0.7f;
        (bool, ItemStack?) used = (true, null), refused = (false, null);

        (bool, ItemStack?) Shoot(string identifier, float speed, float damage = 0, bool pickup = false, short potion = 0)
        {
            Projectiles.Spawn(identifier, world, muzzle, velocity * speed, potion: potion, damage: damage, pickup: pickup);
            BroadcastIn(world, Packets.LevelEvent(1002, at.X, at.Y, at.Z, 0)); // launch sound
            return used;
        }

        if (UseOnMachine(world, name, item, front, facing, at, velocity) is { } done)
            return done;
        switch (name)
        {
            case "arrow":
                return Shoot(ProjectileManager.Arrow, 1.1f, damage: 3, pickup: true, potion: (short)Math.Max(0, item.Meta - 1)); // 2 x speed, rounded up
            case "snowball":
                return Shoot(ProjectileManager.Snowball, 1.1f);
            case "egg" or "blue_egg" or "brown_egg":
                return Shoot(ProjectileManager.Egg, 1.1f);
            case "experience_bottle":
                return Shoot(ProjectileManager.XpBottle, 1.375f);
            case "splash_potion":
                return Shoot(ProjectileManager.SplashPotion, 1.375f, potion: item.Meta);
            case "lingering_potion":
                return Shoot(ProjectileManager.LingeringPotion, 1.375f, potion: item.Meta);
            case "fire_charge":
                return Shoot(ProjectileManager.SmallFireball, 1, damage: 5);
            case "tnt":
                PrimeTnt(x, y, z, world: world);
                return used;
            case "flint_and_steel":
                if (there?.Name == "minecraft:tnt")
                {
                    SetBlockAndUpdate(x, y, z, Blocks.Air, world);
                    PrimeTnt(x, y, z, world: world);
                }
                else if (there is { IsAir: true } && Entities.BlockPhysics.IsSolid(world.GetBlock(x, y - 1, z)))
                    SetBlockAndUpdate(x, y, z, Blocks.ByName("fire")!, world);
                else
                    return refused;
                return (true, item.Damage + 1 >= item.MaxDurability ? null : item.WithDamage(item.Damage + 1));
            case "bone_meal":
                if (!Grow(x, y, z, boneMeal: true, world))
                    return refused;
                BroadcastIn(world, Packets.LevelEvent(2005, x, y, z, 0));
                return used;
            case "bucket":
                if (world.IsWaterlogged(x, y, z))
                    SetWaterlogged(world, x, y, z, false);
                else if (Fluids.IsSource(there))
                    SetBlockAndUpdate(x, y, z, Blocks.Air, world);
                else
                    return null;
                return (true, ItemStack.Of(there!.Name.Contains("lava") ? "lava_bucket" : "water_bucket"));
            case "water_bucket" or "lava_bucket":
                if (there is null || name == "water_bucket" && world.Dimension == 1)
                    return refused;
                if (name == "water_bucket" && Fluids.Waterloggable(there))
                    SetWaterlogged(world, x, y, z, true);
                else if (there.IsAir || Fluids.IsLiquid(there))
                    SetBlockAndUpdate(x, y, z, Fluids.Source(name[..^"_bucket".Length]), world);
                else
                    return refused;
                return (true, ItemStack.Of("bucket"));
        }
        if (name.EndsWith("_spawn_egg"))
            return MobKind.ById.TryGetValue(name[..^"_spawn_egg".Length], out var kind)
                ? Mobs.Spawn(kind, x + 0.5, y, z + 0.5, world) is null ? refused : used
                : null;
        if (name.EndsWith("shulker_box") && item.Block is { } box)
        {
            if (there is not { IsAir: true })
                return refused;
            SetBlockAndUpdate(x, y, z, box, world);
            PlaceShulker(world, x, y, z, item, (byte)facing);
            return used;
        }
        if (name == "wither_skeleton_skull" && item.Block is { } skull)
        {
            if (there is not { IsAir: true })
                return refused;
            skull = BedrockConnection.With(skull, "facing_direction", 1); // on the ground
            SetBlockAndUpdate(x, y, z, skull, world);
            var entity = BlockEntity.For(skull)!;
            entity.Data["Rotation"] = facing switch { 3 => 180f, 4 => 270f, 5 => 90f, _ => 0f }; // it looks at the dispenser
            world.SetBlockEntity(x, y, z, entity);
            BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
            TryBuildWither(world, x, y, z);
            return used;
        }
        if (BedrockConnection.ArmourSlot(name) is { } slot)
            foreach (var player in _players)
            {
                if (!player.IsInGame || player.World != world || player.Inventory.Armour[slot] is not null
                    || Math.Abs(player.Position.X - x - 0.5f) > 0.8f || Math.Abs(player.Position.Z - z - 0.5f) > 0.8f
                    || y < player.Position.Y - BedrockConnection.EyeHeight - 0.5f || y > player.Position.Y + 0.2f)
                    continue;
                if (Events.HasDispenserEquip && !Events.OnDispenserEquip(new DispenserEquipEvent(player, at, slot, item)))
                    return refused;
                player.Inventory.Armour[slot] = item;
                player.Send(InventoryPackets.InventorySlot(InventoryPackets.WindowArmour, slot, item));
                return used;
            }
        return null;
    }

    /// <summary>The contents a shulker box item carries go back into the placed box.</summary>
    internal void PlaceShulker(World world, int x, int y, int z, ItemStack item, byte facing)
    {
        var entity = BlockEntity.For(world.GetBlock(x, y, z)!)!;
        entity.Data["facing"] = facing;
        entity.LoadItemNbt(item);
        world.SetBlockEntity(x, y, z, entity);
        BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
    }

    /// <summary>Puts a water source in the same place as the block, or takes it away.</summary>
    internal void SetWaterlogged(World world, int x, int y, int z, bool water)
    {
        world.SetWaterlogged(x, y, z, water);
        BroadcastIn(world, Packets.UpdateBlock(x, y, z, water ? Fluids.Source("water").NetworkId : Blocks.Air.NetworkId, layer: 1));
        world.Fluids.Wake(x, y, z);
    }

    /// <summary>A waterlogged block was replaced by one that holds no water: broken, it leaves its water behind.</summary>
    internal void WaterReleased(World world, int x, int y, int z)
    {
        BroadcastIn(world, Packets.UpdateBlock(x, y, z, Blocks.Air.NetworkId, layer: 1));
        Schedule(1, () =>
        {
            if (world.GetBlock(x, y, z) is { IsAir: true })
                SetBlockAndUpdate(x, y, z, Fluids.Source("water"), world);
        });
    }
}
