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
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>Blocks that depend on the ones beside them: vines, chorus plants and cactus (rules as Dragonfly, MIT, vine.go and cactus.go).</summary>
public sealed partial class BedrokiaServer
{
    // The block at (x, y, z) breaks by itself, with its drops.
    private void Fall(World world, int x, int y, int z, BlockType block)
    {
        var entity = world.GetBlockEntity(x, y, z);
        if (block.Name != "minecraft:chorus_flower") // it drops only when broken by hand
            foreach (var drop in DropRules.Drops(block, null, _blockRandom))
                DropItem(entity?.OnItem(drop) ?? drop, x + 0.5f, y + 0.25f, z + 0.5f, world: world);
        BroadcastIn(world, Packets.LevelEvent(2001, x, y, z, unchecked((int)block.NetworkId))); // break particles
        SetBlockAndUpdate(x, y, z, Blocks.Air, world);
    }

    /// <summary>The block at (x, y, z) changed: the vines, chorus plants and cacti that touch it may not hold any more.</summary>
    internal void CheckNeighbours(int x, int y, int z, World world)
    {
        if (world.GetBlock(x, y, z) is { Name: "minecraft:cactus" } placed && Support.CactusTouched(world.GetBlock, x, y, z))
            Fall(world, x, y, z, placed);
        for (var face = 0; face < 6; face++)
        {
            var (dx, dy, dz) = BedrockConnection.FaceOffset(face);
            var (nx, ny, nz) = (x + dx, y + dy, z + dz);
            if (world.GetBlock(nx, ny, nz) is not { IsAir: false } block)
                continue;
            switch (block.Name)
            {
                case "minecraft:cactus" when face >= 2 && Support.CactusTouched(world.GetBlock, nx, ny, nz):
                case "minecraft:chorus_plant" or "minecraft:chorus_flower" when !Support.ChorusHeld(world.GetBlock, nx, ny, nz):
                    Fall(world, nx, ny, nz, block);
                    break;
                case "minecraft:vine":
                    var bits = Convert.ToInt32(block.States["vine_direction_bits"]);
                    var kept = Support.VineSides(world.GetBlock, nx, ny, nz, bits);
                    if (kept == bits)
                        break;
                    if (kept == 0)
                        Fall(world, nx, ny, nz, block);
                    else
                        SetBlockAndUpdate(nx, ny, nz, BedrockConnection.With(block, "vine_direction_bits", kept), world);
                    break;
            }
        }
    }

    // Items that touch a cactus are destroyed. Four times a second: an item stays against it, it does not pass through.
    private void DestroyItemsOnCactus(World world)
    {
        if (CurrentTick % 5 != 0)
            return;
        foreach (var item in world.DroppedItems.All.Where(i => TouchesCactus(world, i)).ToList())
        {
            world.DroppedItems.Remove(item);
            BroadcastIn(world, Packets.RemoveActor(item.EntityId));
        }
    }

    private static bool TouchesCactus(World world, DroppedItem item)
    {
        const float reach = 0.2f; // half an item and a little
        for (var bx = (int)MathF.Floor(item.X - reach); bx <= (int)MathF.Floor(item.X + reach); bx++)
        for (var bz = (int)MathF.Floor(item.Z - reach); bz <= (int)MathF.Floor(item.Z + reach); bz++)
        for (var by = (int)MathF.Floor(item.Y - 0.1f); by <= (int)MathF.Floor(item.Y + 0.25f); by++)
            if (world.GetBlock(bx, by, bz)?.Name == "minecraft:cactus")
                return true;
        return false;
    }
}
