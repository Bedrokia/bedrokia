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

using Bedrokia.Server.Events;

namespace Bedrokia.Server.Game;

/// <summary>
/// Flowing water and lava, like vanilla (Dragonfly block/liquid.go, MIT): a liquid falls first, otherwise spreads
/// sideways one level further each block (water 7 blocks, lava 3, lava every 30 ticks and water every 5), dries up
/// when nothing feeds it, two water sources make a third, and water meeting lava makes obsidian or cobblestone.
/// Block states: "liquid_depth" 0 = source, 1-7 = flowing level, 8+ = falling.
/// </summary>
public sealed class Fluids(BedrokiaServer server, World world)
{
    private const int MaxUpdatesPerTick = 2000;

    private readonly SortedDictionary<long, HashSet<long>> _due = [];
    private readonly HashSet<long> _queued = [];

    public static bool IsLiquid(BlockType? block) => block is not null && block.Name is "minecraft:water" or "minecraft:flowing_water"
        or "minecraft:lava" or "minecraft:flowing_lava";

    private static bool IsWater(BlockType block) => block.Name.EndsWith("water");

    public static int Depth(BlockType block) => block.States.TryGetValue("liquid_depth", out var d) ? Convert.ToInt32(d) : 0;

    public static bool IsSource(BlockType? block) => IsLiquid(block) && Depth(block!) == 0;

    public static BlockType Source(string kind) => Liquid(kind, 0, still: true);

    // ponytail: rails and leaves also hold water in vanilla; add them when their other rules (decay) allow it.
    private static readonly string[] WaterloggableEndings = ["_slab", "_stairs", "_fence", "_wall", "_pane", "_door", "trapdoor", "_sign", "_fence_gate",
        "chest", "lantern", "chain", "_bars", "_grate", "shulker_box"];

    /// <summary>Blocks that can share their place with a water source (Dragonfly sourceWaterDisplacer, MIT).</summary>
    public static bool Waterloggable(BlockType block) => _waterloggable.GetOrAdd(block.Name, static name => name.StartsWith("minecraft:") && !name.Contains("double")
        && (WaterloggableEndings.Any(name.EndsWith) || name is "minecraft:ladder" or "minecraft:hopper"
            or "minecraft:brewing_stand" or "minecraft:enchanting_table" or "minecraft:lectern" or "minecraft:fence_gate"
            or "minecraft:kelp" or "minecraft:bubble_column" or "minecraft:dried_ghast" || name.EndsWith("lightning_rod") || name.EndsWith("_coral") || name.EndsWith("_coral_fan") || name.EndsWith("_coral_wall_fan")));

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _waterloggable = new();
    private static readonly BlockType Water = Source("water");

    // The liquid of a block: itself, or the water in a waterlogged one.
    private BlockType? LiquidAt(int x, int y, int z) => world.GetBlock(x, y, z) is { } block && !IsLiquid(block) && !block.IsAir && world.IsWaterlogged(x, y, z)
        ? Water : world.GetBlock(x, y, z);

    // How full a water block is: 8 for a source or falling water, less as it spreads (Java FlowingFluid amount).
    private static int Amount(BlockType block) => Depth(block) is var d && d >= 8 ? 8 : 8 - d;

    /// <summary>
    /// Direction the water at (x, y, z) flows, normalised (zero for still water or no water): towards the lower
    /// neighbours, down for falling water (Java FlowingFluid.getFlow). What pushes TNT and items in streams.
    /// </summary>
    public static (double X, double Y, double Z) Flow(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { } block || !IsLiquid(block) || !IsWater(block))
            return (0, 0, 0);
        var own = Amount(block);
        double fx = 0, fy = 0, fz = 0;
        foreach (var (sx, sz) in Sides)
        {
            var side = world.GetBlock(x + sx, y, z + sz);
            int difference;
            if (side is not null && IsLiquid(side) && IsWater(side))
                difference = own - Amount(side);
            else if (side is null || Entities.BlockPhysics.IsSolid(side))
                continue;
            else if (world.GetBlock(x + sx, y - 1, z + sz) is { } below && IsLiquid(below) && IsWater(below))
                difference = own - (Amount(below) - 8); // spilling down the edge
            else
                continue;
            fx += sx * difference;
            fz += sz * difference;
        }
        if (Depth(block) >= 8)
            fy -= 6;
        var length = Math.Sqrt(fx * fx + fy * fy + fz * fz);
        return length < 1e-6 ? (0, 0, 0) : (fx / length, fy / length, fz / length);
    }

    private static BlockType Liquid(string kind, int depth, bool still = false)
    {
        var name = still ? $"minecraft:{kind}" : $"minecraft:flowing_{kind}";
        return Blocks.ByKey(new BlockType(0, name, new OrderedDictionary<string, object> { ["liquid_depth"] = depth }).Key)
               ?? Blocks.ByName(name) ?? Blocks.Air;
    }

    /// <summary>Something changed at (x, y, z): the liquids there and around must look again.</summary>
    public void Wake(int x, int y, int z)
    {
        foreach (var (dx, dy, dz) in Around)
            if (IsLiquid(LiquidAt(x + dx, y + dy, z + dz)) && !Harden(x + dx, y + dy, z + dz))
                Schedule(x + dx, y + dy, z + dz);
    }

    /// <summary>Lava with water beside or above it hardens at once: a source to obsidian, the rest to cobblestone.</summary>
    private bool Harden(int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { } lava || !IsLiquid(lava) || IsWater(lava)
            || !IsSame(LiquidAt(x, y + 1, z), "water") && !Sides.Any(s => IsSame(LiquidAt(x + s.X, y, z + s.Z), "water")))
            return false;
        Set(x, y, z, Blocks.ByName(Depth(lava) == 0 ? "obsidian" : "cobblestone")!);
        server.BroadcastIn(world, Protocol.Packets.LevelEvent(1004, x, y, z, 0)); // fizz
        return true;
    }

    private static bool IsSame(BlockType? block, string kind) => IsLiquid(block) && IsWater(block!) == (kind == "water");

    private static readonly (int, int, int)[] Around = [(0, 0, 0), (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];
    private static readonly (int X, int Z)[] Sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private void Schedule(int x, int y, int z)
    {
        var key = BlockPos.Pack(x, y, z);
        if (!_queued.Add(key) || LiquidAt(x, y, z) is not { } block)
            return;
        // Lava is faster and flows further in the Nether (vanilla: every 10 ticks, 7 blocks).
        var due = server.CurrentTick + (IsWater(block) || !IsLiquid(block) ? 5 : world.Dimension == 1 ? 10 : 30);
        if (!_due.TryGetValue(due, out var set))
            _due[due] = set = [];
        set.Add(key);
    }

    public void Tick()
    {
        var budget = MaxUpdatesPerTick;
        while (budget > 0 && _due.Count > 0 && _due.First().Key <= server.CurrentTick)
        {
            var (tick, positions) = _due.First();
            _due.Remove(tick);
            foreach (var packed in positions)
            {
                _queued.Remove(packed);
                var (x, y, z) = BlockPos.Unpack(packed);
                Update(x, y, z);
                budget--;
            }
        }
    }

    private void Update(int x, int y, int z)
    {
        if (LiquidAt(x, y, z) is not { } block || !IsLiquid(block))
            return;
        var kind = IsWater(block) ? "water" : "lava";
        if (kind == "water" && IsLiquid(world.GetBlock(x, y, z))) // not the water inside another block
            foreach (var (dx, dz) in Sides)
                if (world.GetBlock(x + dx, y, z + dz)?.Name == "minecraft:blue_ice")
                {
                    server.Form(world, x, y, z, Blocks.Get("brittle_ice", ("age", 0)));
                    return;
                }
        var step = kind == "water" || world.Dimension == 1 ? 1 : 2;
        var depth = Depth(block);

        if (depth != 0)
        {
            // A flowing block keeps the level its best neighbour gives it, or dries up.
            var expected = Incoming(x, y, z, kind, step);
            if (expected is null)
            {
                Set(x, y, z, Blocks.Air);
                return;
            }
            if (expected != depth)
            {
                Set(x, y, z, expected == 0 ? Source(kind) : Liquid(kind, expected.Value));
                return; // the new level spreads on its next update
            }
        }

        var level = depth >= 8 ? 0 : depth;
        if (CanFlowInto(x, y - 1, z, kind, 8, out var below))
        {
            Flow(x, y, z, x, y - 1, z, kind, 8, below);
            return; // falling liquid does not spread sideways
        }
        // Over its own liquid only a source spreads: a waterfall stays one block wide.
        if (level + step > 7 || depth != 0 && IsSame(LiquidAt(x, y - 1, z), kind))
            return;
        // Only towards the nearest hole when there is one close enough (water 4 blocks, lava 2, 4 in the Nether).
        var reach = kind == "water" || world.Dimension == 1 ? 4 : 2;
        var distances = Sides.Select(s => Distance(x + s.X, z + s.Z, y, kind, (-s.X, -s.Z), reach)).ToArray();
        var nearest = distances.Min();
        foreach (var ((dx, dz), distance) in Sides.Zip(distances))
            if (distance == nearest && CanFlowInto(x + dx, y, z + dz, kind, level + step, out var target))
                Flow(x, y, z, x + dx, y, z + dz, kind, level + step, target);
    }

    // How many blocks further the liquid finds a hole to fall in; 100 when it cannot pass or finds none.
    private int Distance(int x, int z, int y, string kind, (int X, int Z) back, int left)
    {
        if (left == 0 || !Passes(x, y, z, kind))
            return left == 0 ? 100 : 1000; // a wall is never as good as open ground
        if (IsSame(world.GetBlock(x, y - 1, z), kind) || Passes(x, y - 1, z, kind))
            return 0;
        var best = 100;
        foreach (var side in Sides)
            if (side != back)
                best = Math.Min(best, 1 + Distance(x + side.X, z + side.Z, y, kind, (-side.X, -side.Z), left - 1));
        return Math.Min(best, 100);
    }

    // Free for this liquid, or already holding some that flows.
    private bool Passes(int x, int y, int z, string kind) =>
        world.GetBlock(x, y, z) is { } block && (IsSame(block, kind) ? Depth(block) != 0 : CanFlowInto(x, y, z, kind, 1, out _));

    // Lowest level a neighbour gives (x, y, z): from above (falling = 8), from the sides (their level + step);
    // water also becomes a source between two sources over solid ground or water.
    private int? Incoming(int x, int y, int z, string kind, int step)
    {
        if (LiquidAt(x, y + 1, z) is { } above && IsLiquid(above) && IsWater(above) == (kind == "water"))
            return 8;
        int? best = null;
        var sources = 0;
        foreach (var (dx, dz) in Sides)
        {
            if (LiquidAt(x + dx, y, z + dz) is not { } side || !IsLiquid(side) || IsWater(side) != (kind == "water"))
                continue;
            var sideDepth = Depth(side);
            if (sideDepth == 0)
                sources++;
            var sideLevel = sideDepth >= 8 ? 0 : sideDepth;
            if (sideLevel + step <= 7)
                best = Math.Min(best ?? 99, sideLevel + step);
        }
        if (kind == "water" && sources >= 2 && (Entities.BlockPhysics.IsSolid(world.GetBlock(x, y - 1, z)) || IsSource(LiquidAt(x, y - 1, z))))
            return 0;
        return best;
    }

    private bool CanFlowInto(int x, int y, int z, string kind, int depth, out BlockType? target)
    {
        target = world.GetBlock(x, y, z);
        if (target is null || y < Chunk.MinY)
            return false;
        if (IsLiquid(target))
        {
            if (IsWater(target) != (kind == "water"))
                return kind == "water" || depth == 8; // water runs into lava, lava only falls onto water
            var current = Depth(target);
            return current != 0 && (current >= 8 ? 0 : current) > (depth >= 8 ? 0 : depth) && depth < 8;
        }
        if (world.IsWaterlogged(x, y, z))
            return false; // a coral in water is not washed away
        // Vanilla: no collision box is not enough, signs, ladders, sugar cane... hold the water back.
        return target.IsAir || !Entities.BlockPhysics.IsSolid(target) && !target.Name.EndsWith("_door") && !target.Name.EndsWith("_sign")
            && !target.Name.EndsWith("_pressure_plate") && target.Name is not ("minecraft:ladder" or "minecraft:reeds" or "minecraft:kelp"
                or "minecraft:portal" or "minecraft:end_gateway" or "minecraft:bubble_column" or "minecraft:structure_void" or "minecraft:powder_snow"
                or "minecraft:moving_block" or "minecraft:seagrass");
    }

    private void Flow(int fromX, int fromY, int fromZ, int x, int y, int z, string kind, int depth, BlockType? target)
    {
        var fluidBlock = Liquid(kind, depth);
        if (server.Events.HasFluidFlow)
        {
            var flowEv = new FluidFlowEvent(new BlockPos(fromX, fromY, fromZ), new BlockPos(x, y, z), fluidBlock);
            if (!server.Events.OnFluidFlow(flowEv))
                return;
            fluidBlock = flowEv.FluidBlock;
        }
        if (server.Events.HasLiquidFlow)
        {
            var liquidEv = new LiquidFlowEvent(new BlockPos(fromX, fromY, fromZ), new BlockPos(x, y, z), (uint)fluidBlock.NetworkId);
            if (!server.Events.OnLiquidFlow(liquidEv))
                return;
            fluidBlock = Blocks.ByNetworkId(liquidEv.LiquidBlockId) ?? fluidBlock; // the event carries a network id
        }
        if (target is not null && IsLiquid(target) && IsWater(target) != (kind == "water"))
        {
            // Water touching lava (vanilla): a lava source turns to obsidian, flowing lava to cobblestone, and lava
            // falling down onto water makes stone (cobblestone generators, stone generators).
            var lavaSource = !IsWater(target) && Depth(target) == 0;
            Set(x, y, z, Blocks.ByName(lavaSource ? "obsidian" : kind == "lava" && fromY > y ? "stone" : "cobblestone")!);
            server.BroadcastIn(world, Protocol.Packets.LevelEvent(1004, x, y, z, 0)); // fizz
            return;
        }
        if (target is not null && !target.IsAir && !IsLiquid(target))
            foreach (var drop in DropRules.Drops(target, null, Random.Shared)) // washed-away plants and torches
                server.DropItem(drop, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
        Set(x, y, z, fluidBlock);
    }

    private void Set(int x, int y, int z, BlockType block)
    {
        if (!world.SetBlock(x, y, z, block))
            return;
        server.BroadcastIn(world, Protocol.Packets.UpdateBlock(x, y, z, block.NetworkId));
        server.NeighboursChanged(world, x, y, z);
        foreach (var (dx, dy, dz) in Around)
            if (dx != 0 || dy != 0 || dz != 0 || IsLiquid(block))
                if (IsLiquid(LiquidAt(x + dx, y + dy, z + dz)) && !Harden(x + dx, y + dy, z + dz))
                    Schedule(x + dx, y + dy, z + dz);
    }
}
