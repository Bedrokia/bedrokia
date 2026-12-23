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
/// <remarks>ponytail: no sliding animation and entities are not pushed; blocks with a block entity do not move, so no
/// container can be lost or copied.</remarks>
internal sealed partial class Redstone
{
    private const int MaxPushed = 12, PistonDelay = 2;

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
            Send(x, z, PistonActor(x, y, z, extended, sticky));
            return;
        }
        if (Allowed(key, extended ? 15 : 0, power) is not { } allowed || allowed > 0 == extended
            || server.Events.HasPistonMove && !server.Events.OnPistonMove(new PistonMoveEvent(new BlockPos(x, y, z), !extended)))
            return;
        var front = Next(key, piston.Dir);
        if (extended)
        {
            Place(front, Blocks.Air);
            if (sticky)
                Push(key, Next(front, piston.Dir), piston.Dir ^ 1, pulling: true);
        }
        else
        {
            if (!Push(key, front, piston.Dir, pulling: false))
                return;
            Place(front, Blocks.Get(sticky ? "sticky_piston_arm_collision" : "piston_arm_collision", ("facing_direction", block.States["facing_direction"])));
        }
        Send(x, z, PistonActor(x, y, z, !extended, sticky));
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
    private bool Push(long piston, long start, int d, bool pulling)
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
            var attached = moved.Select(At).Select(p => new BlockPos(p.X, p.Y, p.Z)).ToList();
            if (!server.Events.OnPistonPush(new PistonPushEvent(new BlockPos(px, py, pz), attached)))
                return false;
        }

        foreach (var key in broken)
            Break(key);
        // The furthest first, so none lands on one that has not moved yet.
        var blocks = moved.Select(k => (Key: k, Block: Block(k)!)).OrderByDescending(b =>
        {
            var (x, y, z) = At(b.Key);
            return x * Step[d].X + y * Step[d].Y + z * Step[d].Z;
        }).ToList();
        foreach (var (key, block) in blocks)
        {
            Place(Next(key, d), block);
            if (!moved.Contains(Next(key, d ^ 1))) // else the block behind fills it: nothing falls in between
                Place(key, Blocks.Air);
        }
        foreach (var (key, _) in blocks)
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
        var (x, y, z) = At(key);
        return !block.Unbreakable && info.Kind != Kind.Arm && !(info.Kind == Kind.Piston && Extended(key, info))
               && BlockEntity.For(block) is null && world.GetBlockEntity(x, y, z) is null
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

    /// <summary>
    /// Block actor of a piston at rest (fields from the Minecraft wiki, Bedrock block entity format): state 0 is in, 2 is out.
    /// </summary>
    internal static OrderedDictionary<string, object> PistonNbt(int x, int y, int z, bool extended, bool sticky) => new()
    {
        ["id"] = "PistonArm", ["x"] = x, ["y"] = y, ["z"] = z, ["isMovable"] = (byte)(extended ? 0 : 1),
        ["Progress"] = extended ? 1f : 0f, ["LastProgress"] = extended ? 1f : 0f,
        ["State"] = (byte)(extended ? 2 : 0), ["NewState"] = (byte)(extended ? 2 : 0), ["Sticky"] = (byte)(sticky ? 1 : 0),
    };

    // BlockActorData, as BlockEntity.DataPacket.
    private static byte[] PistonActor(int x, int y, int z, bool extended, bool sticky) =>
        new BedrockWriter().VarUInt32(56).VarInt32(x).VarInt32(y).VarInt32(z).Bytes(Nbt.Write(PistonNbt(x, y, z, extended, sticky), network: true)).ToArray();
}
