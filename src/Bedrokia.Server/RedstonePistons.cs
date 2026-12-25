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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server;

/// <summary>
/// Pistons: a powered one pushes up to 12 blocks (slime and honey drag their neighbours), a sticky one pulls back what
/// it touches. The blocks move at once: the client draws the arm from the "PistonArm" block actor.
/// </summary>
/// <remarks>ponytail: the arm slides on the client but the blocks jump (sliding them needs "MovingBlock" actors, to check
/// against a real server first), and slime throws nobody. Containers do not move, so none can be lost or copied.</remarks>
internal sealed partial class Redstone
{
    private const int MaxPushed = 12, PistonDelay = 2, PistonWork = 20; // it may move 12 blocks and tell everyone

    private bool Extended(long key, Info piston) => InfoAt(Next(key, piston.Dir)) is { Kind: Kind.Arm } arm && arm.Dir == piston.Dir;

    // The side it pushes to receives nothing.
    private void UpdatePiston(long key, Info piston)
    {
        if (Received(key, exceptSide: piston.Dir) > 0 != Extended(key, piston))
            Later(key, PistonDelay);
    }

    private void MovePiston(long key, BlockType block, Info piston)
    {
        var power = Received(key, exceptSide: piston.Dir);
        var extended = Extended(key, piston);
        var sticky = block.Name == "minecraft:sticky_piston";
        var (x, y, z) = At(key);
        if (power > 0 == extended)
        {
            Show(key, extended ? 2 : 0, sticky);
            return;
        }
        if (Allowed(key, extended ? 15 : 0, power) is not { } allowed || allowed > 0 == extended
            || server.Events.HasPistonMove && !server.Events.OnPistonMove(new PistonMoveEvent(new BlockPos(x, y, z), !extended)))
            return;
        _work += PistonWork;
        var front = Next(key, piston.Dir);
        if (extended)
        {
            Place(front, Blocks.Air);
            if (sticky)
                Push(key, Next(front, piston.Dir), piston.Dir ^ 1, pulling: true);
        }
        else
        {
            var filled = new List<BlockPos> { Pos(front) };
            if (!Push(key, front, piston.Dir, pulling: false, filled))
                return;
            Place(front, Blocks.Get(sticky ? "sticky_piston_arm_collision" : "piston_arm_collision", ("facing_direction", block.States["facing_direction"])));
            PushEntities(filled, Step[piston.Dir]);
        }
        Show(key, extended ? 3 : 1, sticky);
        Later(key, PistonDelay); // then it is seen at rest
        Send(x, z, Network.BedrockConnection.LevelSound(extended ? "piston.in" : "piston.out", x + 0.5f, y + 0.5f, z + 0.5f, -1));
    }

    private void Place(long key, BlockType block)
    {
        var (x, y, z) = At(key);
        server.SetBlockAndUpdate(x, y, z, block, world);
    }

    // The piston went away: so does its arm.
    private void RemoveArm(long key, Info piston)
    {
        if (Extended(key, piston))
            Place(Next(key, piston.Dir), Blocks.Air);
    }

    // Moves the block at start, and all it pushes or drags, one block towards d. False when something holds them.
    private bool Push(long piston, long start, int d, bool pulling, List<BlockPos>? filled = null)
    {
        var moved = new List<long>();
        var broken = new List<long>();
        if (!Add(start, ahead: !pulling))
            return false;
        for (var i = 0; i < moved.Count; i++)
        {
            if (!Add(Next(moved[i], d), ahead: true))
                return false;
            var block = Block(moved[i])!;
            if (block.Name is not ("minecraft:slime" or "minecraft:honey_block"))
                continue;
            for (var side = 0; side < 6; side++)
                if (side != d && Next(moved[i], side) is var beside && Sticks(block, Block(beside)))
                    Add(beside, ahead: false); // one that cannot move is just left behind
        }
        if (moved.Count > MaxPushed)
            return false;
        if (moved.Count > 0 && server.Events.HasPistonPush)
        {
            var (px, py, pz) = At(piston);
            var attached = moved.Select(Pos).ToList();
            if (!server.Events.OnPistonPush(new PistonPushEvent(new BlockPos(px, py, pz), attached)))
                return false;
        }

        foreach (var key in broken)
            Break(key);
        // The furthest first, so none lands on one that has not moved yet.
        var blocks = moved.Select(k => (Key: k, Block: Block(k)!, Entity: EntityAt(k))).OrderByDescending(b =>
        {
            var (x, y, z) = At(b.Key);
            return x * Step[d].X + y * Step[d].Y + z * Step[d].Z;
        }).ToList();
        foreach (var (key, block, entity) in blocks)
        {
            var to = Next(key, d);
            Place(to, block);
            filled?.Add(Pos(to));
            if (entity is not null)
            {
                var (x, y, z) = At(to);
                world.SetBlockEntity(x, y, z, entity);
                Send(x, z, BlockEntity.DataPacket(x, y, z, entity));
            }
            if (!moved.Contains(Next(key, d ^ 1))) // else the block behind fills it: nothing falls in between
                Place(key, Blocks.Air);
        }
        foreach (var (key, _, _) in blocks)
        {
            var (x, y, z) = At(key);
            server.ApplyGravity(x + Step[d].X, y + Step[d].Y, z + Step[d].Z, world);
            server.ApplyGravity(x, y + 1, z, world);
        }
        return true;

        // Takes a block along; false when it cannot move (only a problem when it is in the way).
        bool Add(long key, bool ahead)
        {
            if (moved.Contains(key) || broken.Contains(key))
                return true;
            var (x, y, z) = At(key);
            if (key == piston || y is < Chunk.MinY or > Chunk.MaxY || world.GetBlock(x, y, z) is not { } block)
                return false;
            if (block.IsAir)
                return true;
            if (Breaks(block))
            {
                if (ahead)
                    broken.Add(key);
                return true;
            }
            if (!Movable(key, block) || !ahead && block.Name.EndsWith("glazed_terracotta") || moved.Count > MaxPushed)
                return false;
            moved.Add(key);
            return true;
        }
    }

    // Slime and honey do not stick to each other.
    private static bool Sticks(BlockType block, BlockType? other) =>
        other is not null && (other.Name is not ("minecraft:slime" or "minecraft:honey_block") || other.Name == block.Name);

    private bool Movable(long key, BlockType block)
    {
        var info = Of(block);
        return !block.Unbreakable && info.Kind != Kind.Arm && !(info.Kind == Kind.Piston && Extended(key, info))
               && (EntityAt(key) ?? BlockEntity.For(block))?.Id is null or "Music" or "PistonArm"
               && !block.Name.Contains("obsidian") && block.Name is not ("minecraft:respawn_anchor" or "minecraft:reinforced_deepslate"
                   or "minecraft:enchanting_table" or "minecraft:beacon" or "minecraft:mob_spawner" or "minecraft:trial_spawner" or "minecraft:vault"
                   or "minecraft:lodestone" or "minecraft:conduit" or "minecraft:dispenser" or "minecraft:dropper" or "minecraft:hopper"
                   or "minecraft:brewing_stand" or "minecraft:crafter") && !block.Name.EndsWith("shulker_box");
    }

    // Blocks a piston crushes: they drop instead of moving.
    private static bool Breaks(BlockType block)
    {
        if (BlockEntity.For(block) is not null || Rails.IsRail(block))
            return false;
        var name = block.Name;
        return !Entities.BlockPhysics.IsSolid(block) || name.EndsWith("_door") || name.Contains("leaves")
               || name.EndsWith("_repeater") || name.EndsWith("_comparator") || name.EndsWith("pumpkin") || name.Contains("candle")
               || name is "minecraft:melon_block" or "minecraft:cactus" or "minecraft:cake" or "minecraft:dragon_egg" or "minecraft:flower_pot"
                   or "minecraft:bamboo" or "minecraft:turtle_egg" or "minecraft:lantern" or "minecraft:soul_lantern" or "minecraft:web";
    }

    private void Break(long key)
    {
        var (x, y, z) = At(key);
        if (world.GetBlock(x, y, z) is not { IsAir: false } block)
            return;
        var lower = block.States.GetValueOrDefault("upper_block_bit") is byte and not 0 ? y - 1 : y;
        if (!Fluids.IsLiquid(block) && world.GetBlock(x, lower, z) is { } dropping)
            foreach (var drop in DropRules.Drops(dropping, null, Random.Shared))
                server.DropItem(drop, x + 0.5f, lower + 0.25f, z + 0.5f, world: world);
        if (BlockPlacement.OtherHalf(block, x, y, z) is { } half && world.GetBlock(half.X, half.Y, half.Z)?.Name == block.Name)
            Set(Key(half.X, half.Y, half.Z), Blocks.Air); // without the support check: it would drop a second time
        Place(key, Blocks.Air);
    }

    private static BlockPos Pos(long key)
    {
        var (x, y, z) = At(key);
        return new BlockPos(x, y, z);
    }

    private BlockEntity? EntityAt(long key)
    {
        var (x, y, z) = At(key);
        return world.GetBlockEntity(x, y, z);
    }

    // --- Entities in the way ---

    internal static bool Touches(BlockPos cell, double x, double y, double z, double half, double height) =>
        x + half > cell.X && x - half < cell.X + 1 && z + half > cell.Z && z - half < cell.Z + 1 && y + height > cell.Y && y < cell.Y + 1;

    // Those in the blocks just filled go one block further, as the blocks did, unless a wall is there.
    private void PushEntities(List<BlockPos> cells, (int X, int Y, int Z) by)
    {
        bool Goes(double x, double y, double z, double half, double height) =>
            cells.Any(c => Touches(c, x, y, z, half, height))
            && !Entities.BlockPhysics.IsSolid(world.GetBlock((int)Math.Floor(x + by.X), (int)Math.Floor(y + by.Y + 0.01), (int)Math.Floor(z + by.Z)));
        foreach (var player in server.PlayersList)
            if (player.IsInGame && player.World == world && !player.Dead && player.GameMode != Core.GameMode.Spectator && player.Riding is null
                && player.Position is var (px, eyes, pz) && eyes - Network.BedrockConnection.EyeHeight is var feet && Goes(px, feet, pz, 0.3, 1.8))
                player.Teleport(px + by.X, feet + by.Y, pz + by.Z);
        foreach (var mob in server.Mobs.All)
            if (mob.World == world && !mob.Dead && Goes(mob.X, mob.Y, mob.Z, mob.Width / 2, mob.Height))
                (mob.X, mob.Y, mob.Z) = (mob.X + by.X, mob.Y + by.Y, mob.Z + by.Z);
        foreach (var item in world.DroppedItems.All)
            if (Goes(item.X, item.Y, item.Z, 0.125, 0.25))
                (item.X, item.Y, item.Z) = (item.X + by.X, item.Y + by.Y, item.Z + by.Z);
        foreach (var vehicle in server.Vehicles.All)
            if (vehicle.World == world && Goes(vehicle.X, vehicle.Y, vehicle.Z, vehicle.Width / 2, vehicle.Height))
                (vehicle.X, vehicle.Y, vehicle.Z) = (vehicle.X + by.X, vehicle.Y + by.Y, vehicle.Z + by.Z);
        server.PushTnt(world, cells, by.X, by.Y, by.Z);
    }

    // --- What clients see ---

    /// <summary>
    /// Fields of a piston's block actor (Minecraft wiki, Bedrock block entity format). State: 0 in, 1 pushing, 2 out, 3 pulling.
    /// </summary>
    internal static OrderedDictionary<string, object> PistonData(int state, bool sticky)
    {
        float last = state is 0 or 1 ? 0 : 1;
        return new()
        {
            ["isMovable"] = (byte)(state == 0 ? 1 : 0),
            ["LastProgress"] = last, ["Progress"] = state is 1 or 3 ? 0.5f : last,
            ["State"] = (byte)state, ["NewState"] = (byte)state, ["Sticky"] = (byte)(sticky ? 1 : 0),
        };
    }

    // The chunk keeps where the piston will rest; only the players there see it move.
    private void Show(long key, int state, bool sticky)
    {
        var (x, y, z) = At(key);
        if (EntityAt(key) is not { Id: "PistonArm" } actor)
            actor = new BlockEntity("PistonArm", 0);
        foreach (var (name, value) in PistonData(state, sticky))
            actor.Data[name] = value;
        Send(x, z, BlockEntity.DataPacket(x, y, z, actor));
        foreach (var (name, value) in PistonData(state switch { 1 => 2, 3 => 0, _ => state }, sticky))
            actor.Data[name] = value;
        world.SetBlockEntity(x, y, z, actor);
    }
}
