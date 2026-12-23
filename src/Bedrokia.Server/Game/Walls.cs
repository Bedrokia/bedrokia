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
/// Wall connections, which Bedrock leaves to the server (fences, panes and bars are drawn by the client):
/// "wall_connection_type_*" none/short/tall and "wall_post_bit", as in Dragonfly's (MIT) block/wall.go. Since 1.26.70
/// redstone wire and fire too (redstone_wire.go, fire.go).
/// </summary>
public static class Walls
{
    private static readonly (string Side, int Dx, int Dz)[] Sides = [("north", 0, -1), ("east", 1, 0), ("south", 0, 1), ("west", -1, 0)];

    public static bool IsWall(BlockType? block) => block is not null && block.States.ContainsKey("wall_post_bit");

    /// <summary>The block at (x, y, z) shaped after its neighbours: a wall, redstone wire or fire; any other as it is.</summary>
    public static BlockType Shape(BlockType block, Func<int, int, int, BlockType?> get, int x, int y, int z) =>
        IsWall(block) ? Connect(block, get, x, y, z)
        : block.Name == "minecraft:redstone_wire" ? ConnectWire(block, get, x, y, z)
        : block.Name == "minecraft:trip_wire" ? ConnectString(block, get, x, y, z)
        : block.Name == "minecraft:fire" ? ConnectFire(block, get, x, y, z)
        : Connections.Shape(block, get, x, y, z);

    // Wire runs to wire (one block up or down too) and redstone components; alone it is a cross, with one link a line.
    private static BlockType ConnectWire(BlockType wire, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        static bool IsWire(BlockType? block) => block?.Name == "minecraft:redstone_wire";
        var up = new bool[4];
        var linked = new bool[4];
        var openAbove = !Redstone.Conducts(get(x, y + 1, z)); // glass does not cut wire: the same links as Redstone.Links
        for (var i = 0; i < 4; i++)
        {
            var (_, dx, dz) = Sides[i];
            var side = get(x + dx, y, z + dz);
            up[i] = openAbove && IsWire(get(x + dx, y + 1, z + dz));
            linked[i] = up[i] || IsWire(side) || IsRedstone(side, dx != 0) || !Redstone.Conducts(side) && IsWire(get(x + dx, y - 1, z + dz));
        }
        var count = linked.Count(l => l);
        var states = new OrderedDictionary<string, object>(wire.States);
        for (var i = 0; i < 4; i++)
            states["redstone_" + Sides[i].Side] = up[i] ? "up" : count == 0 || linked[i] || count == 1 && linked[(i + 2) % 4] ? "side" : "none";
        return Blocks.ByKey(new BlockType(0, wire.Name, states).Key) ?? wire;
    }

    // Dragonfly block/string.go: joined to the string beside it, hanging unless it lies on a solid block.
    private static BlockType ConnectString(BlockType wire, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        var states = new OrderedDictionary<string, object>(wire.States) { ["suspended_bit"] = (byte)(BlockPhysics.IsSolid(get(x, y - 1, z)) ? 0 : 1) };
        foreach (var (side, dx, dz) in Sides)
            states["minecraft:connection_" + side] = (byte)(get(x + dx, y, z + dz)?.Name == wire.Name ? 1 : 0);
        return Blocks.ByKey(new BlockType(0, wire.Name, states).Key) ?? wire;
    }

    private static bool IsRedstone(BlockType? block, bool eastWest)
    {
        if (block is null || block.IsAir)
            return false;
        var name = block.Name.Split(':')[^1];
        if (name.EndsWith("_repeater")) // front and back only
            return block.States["minecraft:cardinal_direction"] is "east" or "west" == eastWest;
        return name is "redstone_torch" or "unlit_redstone_torch" or "redstone_block" or "lever" or "observer" or "trapped_chest"
                   or "tripwire_hook" or "target" or "jukebox" or "lectern" or "detector_rail"
               || name.EndsWith("_comparator") || name.EndsWith("_button") || name.EndsWith("_pressure_plate") || name.StartsWith("daylight_detector");
    }

    // Fire standing on something burns there; else it clings to the blocks that burn around it.
    private static BlockType ConnectFire(BlockType fire, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        var below = get(x, y - 1, z);
        var standing = BlockPhysics.IsSolid(below) || BedrokiaServer.Burns(below);
        byte On(BlockType? block) => (byte)(!standing && BedrokiaServer.Burns(block) ? 1 : 0);
        var states = new OrderedDictionary<string, object>(fire.States) { ["minecraft:connection_up"] = On(get(x, y + 1, z)) };
        foreach (var (side, dx, dz) in Sides)
            states["minecraft:connection_" + side] = On(get(x + dx, y, z + dz));
        return Blocks.ByKey(new BlockType(0, fire.Name, states).Key) ?? fire;
    }

    /// <summary>The wall at (x, y, z) shaped after its neighbours.</summary>
    public static BlockType Connect(BlockType wall, Func<int, int, int, BlockType?> get, int x, int y, int z)
    {
        var above = get(x, y + 1, z);
        var states = new OrderedDictionary<string, object>(wall.States);
        var connected = new bool[4];
        for (var i = 0; i < 4; i++)
        {
            var (side, dx, dz) = Sides[i];
            var key = $"wall_connection_type_{side}";
            connected[i] = ConnectsTo(get(x + dx, y, z + dz));
            var tall = connected[i] && above is not null
                       && (IsWall(above) ? above.States[key] is not "none" : BlockPhysics.IsSolid(above));
            states[key] = !connected[i] ? "none" : tall ? "tall" : "short";
        }
        var straight = connected is [true, false, true, false] or [false, true, false, true];
        var post = !straight || (IsWall(above) ? Convert.ToInt32(above!.States["wall_post_bit"]) == 1
            : above is { IsAir: false } && !BlockPhysics.IsSolid(above)); // torches, lanterns... stand on a post
        states["wall_post_bit"] = (byte)(post ? 1 : 0);
        return Blocks.ByKey(new BlockType(0, wall.Name, states).Key) ?? wall;
    }

    private static bool ConnectsTo(BlockType? block) => block is not null && !block.IsAir && (IsWall(block)
        || block.Name.Contains("fence_gate") || block.Name.EndsWith("glass_pane") || block.Name.EndsWith("_bars")
        || BlockPhysics.IsSolid(block) && !block.Name.EndsWith("_fence") && !block.Name.Contains("leaves"));
}
