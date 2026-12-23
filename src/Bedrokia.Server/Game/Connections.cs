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

using Bedrokia.Server.Entities;

namespace Bedrokia.Server.Game;

/// <summary>
/// Shapes the server gives since 1.26.70, as Dragonfly (MIT) block/connections.go, model/fence.go, model/thin.go and
/// stairs.go: the sides fences, panes and bars join, stairs corners, gates lowered between walls. Also chorus plants,
/// dripstone and hanging moss.
/// </summary>
public static class Connections
{
    private static readonly (string Side, int X, int Y, int Z, int Face)[] Sides =
        [("down", 0, -1, 0, 0), ("up", 0, 1, 0, 1), ("north", 0, 0, -1, 2), ("south", 0, 0, 1, 3), ("west", -1, 0, 0, 4), ("east", 1, 0, 0, 5)];

    public static BlockType Shape(BlockType block, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        if (!block.Name.StartsWith("minecraft:"))
            return block;
        if (block.States.ContainsKey("minecraft:corner"))
            return With(block, "minecraft:corner", Corner(block, get, x, y, z));
        if (block.States.ContainsKey("minecraft:connection_north"))
        {
            var chorus = block.Name == "minecraft:chorus_plant";
            if (!chorus && !IsFence(block) && !IsThin(block))
                return block;
            var states = new OrderedDictionary<string, object>(block.States);
            foreach (var (side, dx, dy, dz, face) in Sides)
                if (chorus || dy == 0)
                    states["minecraft:connection_" + side] = (byte)(get(x + dx, y + dy, z + dz) is { } other && (chorus
                        ? other.Name is "minecraft:chorus_plant" or "minecraft:chorus_flower" || dy < 0 && other.Name == "minecraft:end_stone"
                        : Joins(block, other, face ^ 1)) ? 1 : 0);
            return Blocks.ByKey(new BlockType(0, block.Name, states).Key) ?? block;
        }
        if (block.States.ContainsKey("in_wall_bit"))
        {
            var alongX = block.States["minecraft:cardinal_direction"] is "north" or "south";
            var walls = alongX ? Walls.IsWall(get(x - 1, y, z)) || Walls.IsWall(get(x + 1, y, z)) : Walls.IsWall(get(x, y, z - 1)) || Walls.IsWall(get(x, y, z + 1));
            return With(block, "in_wall_bit", (byte)(walls ? 1 : 0));
        }
        if (block.States.ContainsKey("dripstone_thickness"))
            return With(block, "dripstone_thickness", Thickness(block, get, x, y, z));
        if (block.Name == "minecraft:pale_hanging_moss")
            return With(block, "tip", (byte)(get(x, y - 1, z)?.Name == block.Name ? 0 : 1));
        return block;
    }

    private static BlockType With(BlockType block, string key, object value) => Network.BedrockConnection.With(block, key, value);

    private static bool IsFence(BlockType block) => block.Name.EndsWith("_fence");
    private static bool IsThin(BlockType block) => block.Name.EndsWith("glass_pane") || block.Name.EndsWith("_bars");

    // Whether a fence or a pane joins the block beside it, whose side towards it is `face`.
    private static bool Joins(BlockType block, BlockType other, int face)
    {
        if (IsFence(block))
        {
            if (IsFence(other))
                return block.Name == "minecraft:nether_brick_fence" == (other.Name == "minecraft:nether_brick_fence");
            if (other.States.ContainsKey("in_wall_bit"))
                return true;
        }
        else if (IsThin(other) || Walls.IsWall(other))
            return true;
        return FullSide(other, face);
    }

    // ponytail: full blocks, glass and the back of stairs; other partly full sides (pistons, hoppers...) do not join.
    private static bool FullSide(BlockType block, int face) => Redstone.Conducts(block)
        || block.Name.EndsWith("glass") || block.Name is "minecraft:glowstone" or "minecraft:ice" or "minecraft:sea_lantern" or "minecraft:redstone_block"
        || block.States.ContainsKey("weirdo_direction") && StairsFace(block) == face;

    // The face stairs climb towards.
    private static int StairsFace(BlockType stairs) => Convert.ToInt32(stairs.States["weirdo_direction"]) switch { 0 => 5, 1 => 4, 2 => 3, _ => 2 };

    private static int Right(int face) => face switch { 2 => 5, 5 => 3, 3 => 4, _ => 2 };

    private static string Corner(BlockType stairs, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        var facing = StairsFace(stairs);
        var (left, right) = (Right(facing) ^ 1, Right(facing));
        BlockType? At(int face)
        {
            var (dx, dy, dz) = Network.BedrockConnection.FaceOffset(face);
            return get(x + dx, y + dy, z + dz) is { } other && other.States.ContainsKey("minecraft:corner")
                && Convert.ToInt32(other.States["upside_down_bit"]) == Convert.ToInt32(stairs.States["upside_down_bit"]) ? other : null;
        }
        bool Continued(int face) => At(face) is { } side && side.Name == stairs.Name && StairsFace(side) == facing;
        if (At(facing) is { } front)
        {
            if (StairsFace(front) == left && !Continued(right))
                return "outer_left";
            if (StairsFace(front) == right && !Continued(left))
                return "outer_right";
        }
        if (At(facing ^ 1) is { } back)
        {
            if (StairsFace(back) == left && !Continued(left))
                return "inner_left";
            if (StairsFace(back) == right && !Continued(right))
                return "inner_right";
        }
        return "none";
    }

    // From the point back to the root: tip (or two points merged), frustum, middle, base.
    private static string Thickness(BlockType stone, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        var hanging = Convert.ToInt32(stone.States["hanging"]);
        var ahead = hanging != 0 ? -1 : 1;
        bool Same(int dy, int hangs) => get(x, y + dy, z) is { } other && other.Name == stone.Name && Convert.ToInt32(other.States["hanging"]) == hangs;
        if (Same(ahead, hanging ^ 1))
            return "merge";
        if (!Same(ahead, hanging))
            return "tip";
        if (!Same(ahead * 2, hanging)) // what is ahead is a point
            return "frustum";
        return Same(-ahead, hanging) ? "middle" : "base";
    }
}
