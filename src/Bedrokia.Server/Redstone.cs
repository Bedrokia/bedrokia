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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>
/// The redstone of one world: sources, wire, repeaters, comparators, and the blocks that react to power (pistons are in
/// RedstonePistons.cs). Rules from the Minecraft wiki; torch attachment, note sound and the split between strong and weak
/// power follow Dragonfly (MIT) world/redstone.go and block/redstone_*.go.
/// Nothing is scanned: <see cref="World.SetBlock"/> reports each change, which queues the components it can reach, and
/// delayed components wait in a queue ordered by due tick. A tick does at most <see cref="MaxWork"/> steps, the rest
/// waits for the next one. Unloaded chunks are never loaded: their blocks read as null and power nothing.
/// Directions are Bedrock faces: 0 down, 1 up, 2 north, 3 south, 4 west, 5 east; the opposite is d ^ 1.
/// </summary>
/// <remarks>Delays and comparator levels are not saved: the components of a loaded chunk look at their inputs again
/// (<see cref="Waiting"/>), so a clock goes on. ponytail: only a pulse shorter than a repeater's delay can be lost.</remarks>
internal sealed partial class Redstone(BedrokiaServer server, World world)
{
    /// <summary>Steps (a component or a wire looked at) per world and tick: a few milliseconds.</summary>
    internal const int MaxWork = 8000;

    private const int LampOffDelay = 4, DispenserDelay = 4, TorchDelay = 2, ComparatorDelay = 2, ObserverDelay = 2;
    private const int BurnoutFlips = 8, BurnoutWindow = 60, BurnoutRest = 160;

    // --- What each block state is, worked out once per state ---

    private enum Kind : byte
    {
        None, Block, Lever, Button, Plate, Detector, Observer, Daylight, Target, TrappedChest, // sources
        Hook, Tripwire, Wire, Torch, Repeater, Comparator,                     // they receive and emit
        Lamp, Openable, Tnt, Note, Rail, Dispenser, Hopper, Shelf, Bulb, Piston, // they only receive
        Arm,
    }

    /// <param name="Dir">Towards the block it is attached to, reads, observes or pushes.</param>
    /// <param name="Level">Power given when it is a plain source, or the wire's signal.</param>
    /// <param name="Sides">Wire: bit d is set when it runs towards d.</param>
    private sealed record Info(Kind Kind, bool Conducts, int Dir = 0, int Level = 0, int Sides = 0, int Delay = 0, bool Subtract = false, bool Locked = false)
    {
        public bool On => Level > 0;
        public bool Receives => Kind is >= Kind.Hook and <= Kind.Piston;
    }

    private static readonly Info Nothing = new(Kind.None, false);
    private static Info?[] _infos = [];

    private static Info Of(BlockType? block)
    {
        if (block is null || block.IsAir)
            return Nothing;
        var table = _infos;
        if (block.Id >= table.Length)
        {
            var grown = new Info?[Math.Max(Blocks.Count, block.Id + 1)];
            Array.Copy(table, grown, table.Length);
            _infos = table = grown;
        }
        return table[block.Id] ??= Read(block);
    }

    private static Info Read(BlockType block)
    {
        var name = block.Name.StartsWith("minecraft:") ? block.Name["minecraft:".Length..] : "";
        int Int(string key) => block.States.TryGetValue(key, out var v) ? Convert.ToInt32(v) : 0;
        int Side(string key) => block.States.GetValueOrDefault(key) switch { "up" => 1, "north" => 2, "south" => 3, "west" => 4, "east" => 5, _ => 0 };
        int On(string key) => Int(key) != 0 ? 15 : 0;
        // Horizontal pistons store the opposite of the side they push to (minecraft-data blocksJ2B.json).
        int Pushes() => Int("facing_direction") is var f and > 1 ? f ^ 1 : Int("facing_direction");
        switch (name)
        {
            case "redstone_block": return new(Kind.Block, false, Level: 15);
            case "daylight_detector" or "daylight_detector_inverted": return new(Kind.Daylight, false, Level: Int("redstone_signal"));
            case "target": return new(Kind.Target, true);
            case "trapped_chest" or "jukebox" or "sculk_sensor" or "calibrated_sculk_sensor": return new(Kind.TrappedChest, false);
            case "tripwire_hook": return new(Kind.Hook, false, Support.HeldFrom(block), On("powered_bit"));
            case "trip_wire": return new(Kind.Tripwire, false, Level: On("powered_bit"), Delay: Int("attached_bit"), Locked: Int("disarmed_bit") != 0);
            case "lever":
                var direction = (string)block.States["lever_direction"];
                return new(Kind.Lever, false, direction.StartsWith("up_") ? 0 : direction.StartsWith("down_") ? 1 : Side("lever_direction") ^ 1, On("open_bit"));
            case "detector_rail": return new(Kind.Detector, false, 0, On("rail_data_bit"));
            case "observer": return new(Kind.Observer, false, Side("minecraft:facing_direction"), On("powered_bit"));
            case "redstone_wire":
                var sides = 0;
                foreach (var (side, bit) in new[] { ("north", 4), ("south", 8), ("west", 16), ("east", 32) })
                    if (block.States["redstone_" + side] is not "none")
                        sides |= bit;
                return new(Kind.Wire, false, 0, Int("redstone_signal"), sides);
            // The torch's state names the side of the block that holds it ("top": it stands on the ground).
            case "redstone_torch" or "unlit_redstone_torch":
                return new(Kind.Torch, false, Side("torch_facing_direction"), name == "redstone_torch" ? 15 : 0);
            case "powered_repeater" or "unpowered_repeater":
                return new(Kind.Repeater, false, Side("minecraft:cardinal_direction"), name == "powered_repeater" ? 15 : 0,
                    Delay: (Int("repeater_delay") + 1) * 2, Locked: Int("locked") != 0);
            case "powered_comparator" or "unpowered_comparator":
                return new(Kind.Comparator, false, Side("minecraft:cardinal_direction"), name == "powered_comparator" ? 15 : 0, Subtract: Int("output_subtract_bit") != 0);
            case "redstone_lamp" or "lit_redstone_lamp": return new(Kind.Lamp, true, Level: name == "lit_redstone_lamp" ? 15 : 0);
            case "tnt": return new(Kind.Tnt, false);
            case "lectern": return new(Kind.Block, false, Level: On("powered_bit"));
            case "noteblock": return new(Kind.Note, true);
            case "bell": return new(Kind.Note, false); // not a whole cube: power stops there, and nobody suffocates in it
            case "golden_rail" or "activator_rail": return new(Kind.Rail, false, Level: On("rail_data_bit"));
            case "dispenser" or "dropper" or "crafter": return new(Kind.Dispenser, true, Level: On("triggered_bit"));
            case "hopper": return new(Kind.Hopper, false, Level: On("toggle_bit"));
            case "piston" or "sticky_piston": return new(Kind.Piston, false, Pushes());
            case "piston_arm_collision" or "sticky_piston_arm_collision": return new(Kind.Arm, false, Pushes());
        }
        if (name.EndsWith("_button"))
            return new(Kind.Button, false, Int("facing_direction") ^ 1, On("button_pressed_bit"));
        if (name.EndsWith("lightning_rod"))
            return new(Kind.Button, false, Int("facing_direction") ^ 1, On("powered_bit"));
        if (name.EndsWith("_pressure_plate"))
            return new(Kind.Plate, false, 0, Int("redstone_signal"));
        if (name.EndsWith("_shelf"))
            return new(Kind.Shelf, false, Level: On("powered_bit"));
        if (name.EndsWith("copper_bulb"))
            return new(Kind.Bulb, false, Level: On("powered_bit"));
        if (name.Contains("door") || name.Contains("fence_gate"))
            return new(Kind.Openable, false, Level: On("open_bit"));
        return new(Kind.None, FullCube(name, block));
    }

    // Only opaque full cubes carry power (the "transparent" blocks of minecraft-data do not).
    private static bool FullCube(string name, BlockType block)
    {
        if (!BlockPhysics.IsSolid(block) || name.EndsWith("slab") && !name.Contains("double"))
            return false;
        foreach (var part in NotCubes)
            if (name.Contains(part))
                return name == "sea_lantern";
        return !NotCubeNames.Contains(name);
    }

    private static readonly string[] NotCubes =
    [
        "glass", "leaves", "stairs", "fence", "_wall", "chest", "shulker_box", "carpet", "candle", "skull", "_head", "anvil", "cauldron",
        "lantern", "campfire", "_bars", "copper_chain", "lightning_rod", "sculk_s", "_sign", "torch", "azalea", "amethyst_bud", "copper_grate",
        "golem_statue", "_shelf", "end_portal", "ice_crystal", "icicle", "spike", "dripstone", "_egg", "chorus", "heavy_core", "end_rod", "_pot",
    ];

    private static readonly HashSet<string> NotCubeNames =
    [
        "glowstone", "bed", "straw_bed", "mob_spawner", "trial_spawner", "vault", "farmland", "grass_path", "ice", "frosted_ice", "brittle_ice",
        "cactus", "cake", "waterlily", "brewing_stand", "cocoa", "beacon", "slime", "honey_block", "border_block", "barrier", "conduit", "lectern", "grindstone",
        "stonecutter_block", "stonecutter", "bell", "composter", "big_dripleaf", "amethyst_cluster", "mangrove_roots", "pitcher_crop", "dried_ghast", "iron_chain",
        "shelf_mushroom", "compound_creator", "material_reducer", "element_constructor", "lab_table", "enchanting_table", "bamboo", "moving_block",
        "invisible_bedrock", "chemical_heat", "snow_layer", "ladder", "scaffolding", "frame", "glow_frame", "sea_pickle", "red_shrub",
        "camera", "chalkboard",
    ];

    /// <summary>True when power goes through <paramref name="block"/> (and when it cuts the wire that climbs past it).</summary>
    internal static bool Conducts(BlockType? block) => Of(block).Conducts;

    // --- Positions ---

    private static readonly (int X, int Y, int Z)[] Step = [(0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1), (-1, 0, 0), (1, 0, 0)];

    // 26 bits of x, 26 of z, 12 of y: one long is a cheap key.
    private static long Key(int x, int y, int z) => (long)x << 38 | (long)(z & 0x3FFFFFF) << 12 | (uint)(y & 0xFFF);
    private static (int X, int Y, int Z) At(long key) => ((int)(key >> 38), (int)(key << 52 >> 52), (int)(key << 26 >> 38));

    private static long Next(long key, int d)
    {
        var (x, y, z) = At(key);
        return Key(x + Step[d].X, y + Step[d].Y, z + Step[d].Z);
    }

    private BlockType? Block(long key)
    {
        var (x, y, z) = At(key);
        return world.GetBlock(x, y, z);
    }

    private Info InfoAt(long key) => Of(Block(key));

    // --- Power ---

    /// <summary>Power (0-15) received by the block at (x, y, z), directly or through a powered block next to it.</summary>
    internal static int PowerAt(World world, int x, int y, int z) => world.Redstone?.Received(Key(x, y, z)) ?? 0;

    private int Received(long key, int exceptSide = -1)
    {
        var power = 0;
        for (var d = 0; d < 6 && power < 15; d++)
            if (d != exceptSide)
                power = Math.Max(power, Input(key, d, dust: true));
        return power;
    }

    // What the block on side d gives to the one at key. Dust alone does not power other dust through a block.
    private int Input(long key, int d, bool dust)
    {
        var from = Next(key, d);
        var info = InfoAt(from);
        if (info.Conducts)
            return Math.Max(Weak(info, from, d ^ 1), Through(from, dust));
        return info.Kind == Kind.Wire && !dust ? 0 : Weak(info, from, d ^ 1);
    }

    // The power inside a solid block: strong sources, and dust running into it.
    private int Through(long key, bool dust)
    {
        var power = 0;
        for (var d = 0; d < 6 && power < 15; d++)
        {
            var from = Next(key, d);
            var info = InfoAt(from);
            power = Math.Max(power, info.Kind == Kind.Wire ? dust ? Weak(info, from, d ^ 1) : 0 : Strong(info, from, d ^ 1));
        }
        return power;
    }

    private int Weak(Info info, long key, int towards) => info.Kind switch
    {
        Kind.Block or Kind.Lever or Kind.Button or Kind.Plate or Kind.Detector or Kind.Daylight or Kind.Hook => info.Level,
        Kind.Target or Kind.TrappedChest => _emitted.GetValueOrDefault(key),
        Kind.Wire => towards == 0 || (info.Sides >> towards & 1) != 0 ? info.Level : 0,
        Kind.Torch => towards != info.Dir ? info.Level : 0,
        Kind.Repeater or Kind.Observer => towards == (info.Dir ^ 1) ? info.Level : 0,
        Kind.Comparator => info.On && towards == (info.Dir ^ 1) ? _comparators.GetValueOrDefault(key, 15) : 0,
        _ => 0,
    };

    private int Strong(Info info, long key, int towards) => info.Kind switch
    {
        Kind.Lever or Kind.Button or Kind.Plate or Kind.Detector or Kind.Hook => towards == info.Dir ? info.Level : 0,
        Kind.TrappedChest => towards == 0 ? Weak(info, key, towards) : 0,
        Kind.Torch => towards == 1 ? info.Level : 0,
        Kind.Repeater or Kind.Observer or Kind.Comparator => Weak(info, key, towards),
        _ => 0,
    };

    // --- What waits ---

    private readonly Queue<long> _queue = new();
    private readonly HashSet<long> _queued = [];
    private readonly PriorityQueue<long, (long Due, long Order)> _later = new();
    private readonly HashSet<long> _waiting = []; // positions in _later: one pending change per block
    private long _order;
    private int _work;

    // Level of the comparators that are on, last power of the powered consumers, recent flips of the torches.
    private readonly Dictionary<long, int> _comparators = [], _power = [];
    private readonly Dictionary<long, List<long>> _torchFlips = [];

    /// <summary>Components waiting for a later tick because this one was full (for tests).</summary>
    internal int Backlog => _queue.Count;

    private void Enqueue(long key)
    {
        if (_queued.Add(key))
            _queue.Enqueue(key);
    }

    private void Later(long key, int ticks)
    {
        if (_waiting.Add(key))
            _later.Enqueue(key, (server.CurrentTick + ticks, _order++));
    }

    private bool _powerOnly; // a wire only changed its signal: the wires around are settled already

    /// <summary>A block changed: queues the components it may power or cut, and pulses the observers looking at it.</summary>
    internal void Changed(int x, int y, int z, BlockType old, BlockType now)
    {
        if (old == now)
            return;
        var key = Key(x, y, z);
        Info was = Of(old), info = Of(now);
        if (was.Kind != info.Kind)
        {
            _comparators.Remove(key);
            _power.Remove(key);
            _torchFlips.Remove(key);
            _emitted.Remove(key);
            if (info.Kind == Kind.Daylight)
                _sensors.Add(key);
            if (was is { Kind: Kind.Tripwire, Delay: 1, Locked: false })
                StringBroke(key);
            if (was.Kind == Kind.Piston)
                RemoveArm(key, was);
            if (info.Kind == Kind.Piston)
                Later(key, PistonDelay); // it also tells the clients how it stands
        }
        if (info.Receives && !_powerOnly)
            Enqueue(key);
        var component = was.Kind != Kind.None || info.Kind != Kind.None;
        for (var d = 0; d < 6; d++)
            if (Next(key, d) is var next && InfoAt(next) is { Kind: Kind.Observer, On: false } eye && eye.Dir == (d ^ 1))
                Later(next, ObserverDelay);
        MarkAround(key, component);
    }

    private void MarkAround(long key, bool component)
    {
        for (var d = 0; d < 6; d++)
        {
            var next = Next(key, d);
            var near = InfoAt(next);
            Mark(next, near);
            // Power crosses solid blocks, and wire links to wire one block up or down beside it.
            if (component && (near.Conducts || !_powerOnly && d < 2))
                for (var e = 0; e < 6; e++)
                    if (e != (d ^ 1))
                        Mark(Next(next, e));
        }
    }

    private void Mark(long key) => Mark(key, InfoAt(key));

    private void Mark(long key, Info info)
    {
        if (info.Receives && !(_powerOnly && info.Kind == Kind.Wire))
            Enqueue(key);
    }

    /// <summary>The contents of the container at (x, y, z) changed: the comparators reading it look again.</summary>
    internal void ContainerChanged(int x, int y, int z)
    {
        var key = Key(x, y, z);
        for (var d = 2; d < 6; d++)
        {
            var next = Next(key, d);
            if (InfoAt(next).Conducts)
                next = Next(next, d);
            if (InfoAt(next) is { Kind: Kind.Comparator } info && info.Dir == (d ^ 1))
                Enqueue(next);
        }
    }

    internal void Tick()
    {
        WakeChunks();
        LookAround();
        TickPlates();
        TickSensors();
        _work = 0;
        while (_work < MaxWork && _later.TryPeek(out var key, out var when) && when.Due <= server.CurrentTick)
        {
            _later.Dequeue();
            _waiting.Remove(key);
            _work++;
            if (Held(key, due: true))
                continue;
            var before = _work;
            Due(key);
            Spend(key, _work - before + 1);
        }
        while (_work < MaxWork && _queue.TryDequeue(out var key))
        {
            _queued.Remove(key);
            _work++;
            if (Held(key, due: false))
                continue;
            var before = _work;
            Update(key);
            Spend(key, _work - before + 1);
        }
    }

    // --- Machines made to slow the server down: nothing runs without a player around, and a chunk has a budget ---

    private const int Window = 20, BusyWarning = 10, BusyReminder = 600;
    private readonly HashSet<long> _awake = [];
    private readonly Dictionary<long, int> _spent = [], _busy = []; // steps of this second, seconds in a row over the limit
    private readonly Dictionary<long, HashSet<(long Key, bool Due)>> _held = []; // what waits, by chunk
    private long _nextLook;

    /// <summary>No player is near this chunk: its redstone and hoppers wait.</summary>
    internal bool Asleep(int cx, int cz) => server is { LimitRedstone: true, Config.RedstoneDistance: > 0 } && !_awake.Contains(World.ChunkKey(cx, cz));

    private bool Full(long chunk) => server is { LimitRedstone: true, Config.RedstoneChunkLimit: > 0 and var limit } && _spent.GetValueOrDefault(chunk) >= limit;

    private static (int X, int Z) ChunkOf(long key) => At(key) is var (x, _, z) ? (x >> 4, z >> 4) : default;

    private void Spend(long key, int work)
    {
        var (cx, cz) = ChunkOf(key);
        var chunk = World.ChunkKey(cx, cz);
        _spent[chunk] = _spent.GetValueOrDefault(chunk) + work;
    }

    // Kept with what it was about to do, so that no pulse is lost.
    private bool Held(long key, bool due)
    {
        var (cx, cz) = ChunkOf(key);
        var chunk = World.ChunkKey(cx, cz);
        if (!Asleep(cx, cz) && !Full(chunk))
            return false;
        if (!_held.TryGetValue(chunk, out var waiting))
            _held[chunk] = waiting = [];
        waiting.Add((key, due));
        return true;
    }

    // Once a second: who is near what, a new budget, and what waited goes on.
    private void LookAround()
    {
        if (server.CurrentTick < _nextLook)
            return;
        _nextLook = server.CurrentTick + Window;
        _awake.Clear();
        var reach = server.Config.RedstoneDistance;
        foreach (var player in server.PlayersList)
        {
            if (!player.IsInGame || player.World != world)
                continue;
            var (px, pz) = player.ChunkPosition;
            for (var x = px - reach; x <= px + reach; x++)
            for (var z = pz - reach; z <= pz + reach; z++)
                _awake.Add(World.ChunkKey(x, z));
        }

        foreach (var chunk in _busy.Keys.Where(c => !Full(c)).ToList())
            _busy.Remove(chunk);
        foreach (var chunk in _spent.Keys.Where(Full))
            _busy[chunk] = _busy.GetValueOrDefault(chunk) + 1;
        _spent.Clear();

        foreach (var (chunk, waiting) in _held.ToList())
        {
            var (cx, cz) = ChunkOf(waiting.First().Key);
            if (Asleep(cx, cz))
                continue;
            if (_busy.GetValueOrDefault(chunk) % BusyReminder == BusyWarning)
                server.Logger.Warn($"A redstone machine is slowed down in {server.NameOf(world)}, around {cx * 16 + 8} {At(waiting.First().Key).Y} {cz * 16 + 8} (redstone-chunk-limit).");
            _held.Remove(chunk);
            foreach (var (key, due) in waiting)
                if (due)
                    Later(key, 0);
                else
                    Enqueue(key);
        }
    }

    // --- Changing blocks ---

    private static readonly Dictionary<(ushort, string, string?, int), BlockType> Variants = [];

    // The block under another name and/or with one state changed; kept, since building a state key is slow.
    private static BlockType Variant(BlockType block, string name, string? state = null, int value = 0)
    {
        lock (Variants)
        {
            if (Variants.TryGetValue((block.Id, name, state, value), out var known))
                return known;
            var states = new OrderedDictionary<string, object>(block.States);
            if (state is not null && states.TryGetValue(state, out var now))
                states[state] = now is byte ? (object)(byte)value : value;
            return Variants[(block.Id, name, state, value)] = Blocks.ByKey(new BlockType(0, name, states).Key) ?? block;
        }
    }

    // Same place, same shape, another look: no need for the support, fluid and connection checks of SetBlockAndUpdate.
    private void Set(long key, BlockType block)
    {
        var (x, y, z) = At(key);
        if (world.SetBlock(x, y, z, block))
            Send(x, z, Packets.UpdateBlock(x, y, z, block.NetworkId));
    }

    private void Set(long key, string state, int value)
    {
        if (Block(key) is { } block && Variant(block, block.Name, state, value) is var changed && changed != block)
            Set(key, changed);
    }

    private void Rename(long key, string name)
    {
        if (Block(key) is { } block)
            Set(key, Variant(block, "minecraft:" + name));
    }

    // Only to the players who can see it: clocks far away would flood everyone.
    private void Send(int x, int z, byte[] packet)
    {
        foreach (var player in server.PlayersList)
        {
            if (!player.IsInGame || player.World != world)
                continue;
            var (cx, cz) = player.ChunkPosition;
            var reach = player.ViewRadius + 2;
            if (Math.Abs((x >> 4) - cx) <= reach && Math.Abs((z >> 4) - cz) <= reach)
                player.Send(packet);
        }
    }

    // Plugins may cancel or change the power a block gets; null when cancelled.
    private int? Allowed(long key, int old, int power)
    {
        if (!server.Events.HasRedstonePower)
            return power;
        var (x, y, z) = At(key);
        var ev = new RedstonePowerEvent(new BlockPos(x, y, z), old, power);
        return server.Events.OnRedstonePower(ev) ? Math.Clamp(ev.NewPower, 0, 15) : null;
    }

    // --- Updates: what a component does when something changed around it ---

    private void Update(long key)
    {
        if (Freeze(key) || Block(key) is not { } block)
            return;
        var info = Of(block);
        switch (info.Kind)
        {
            case Kind.Wire:
                UpdateWire(key, info.Level);
                break;
            case Kind.Hook:
                UpdateHook(key, info);
                break;
            case Kind.Tripwire:
                foreach (var hook in HooksAround(key))
                    Enqueue(hook);
                break;
            case Kind.Torch:
                if (info.On == Input(key, info.Dir, dust: true) > 0)
                    Later(key, TorchDelay);
                break;
            case Kind.Repeater:
                // A repeater or comparator pointing into its side locks it.
                var locked = SideInput(key, info, onlyDiodes: true) > 0;
                if (locked != info.Locked)
                    Set(key, "locked", locked ? 1 : 0);
                if (!locked && info.On != Input(key, info.Dir, dust: true) > 0)
                    Later(key, info.Delay);
                break;
            case Kind.Comparator:
                var level = ComparatorLevel(key, info);
                if (level != _comparators.GetValueOrDefault(key) || level > 0 != info.On)
                    Later(key, ComparatorDelay);
                break;
            case Kind.Piston:
                UpdatePiston(key, info);
                break;
            case > Kind.Comparator and < Kind.Piston:
                UpdateConsumer(key, block, info);
                break;
        }
    }

    private void Due(long key)
    {
        if (Freeze(key) || Block(key) is not { } block)
            return;
        var info = Of(block);
        switch (info.Kind)
        {
            case Kind.Torch:
                FlipTorch(key, info);
                break;
            case Kind.Repeater when !info.Locked:
                var powered = Input(key, info.Dir, dust: true) > 0;
                if (info.On && powered)
                    break;
                Rename(key, info.On ? "unpowered_repeater" : "powered_repeater");
                if (!info.On && !powered) // a pulse shorter than the delay comes out as long as the delay
                    Later(key, info.Delay);
                break;
            case Kind.Comparator:
                var level = ComparatorLevel(key, info);
                if (level > 0)
                    _comparators[key] = level;
                else
                    _comparators.Remove(key);
                var shown = Variant(block, level > 0 ? "minecraft:powered_comparator" : "minecraft:unpowered_comparator", "output_lit_bit", level > 0 ? 1 : 0);
                if (shown != block)
                    Set(key, shown);
                else // another level, the same block: the front has to be told
                {
                    var front = Next(key, info.Dir ^ 1);
                    Mark(front);
                    if (InfoAt(front).Conducts)
                        for (var d = 0; d < 6; d++)
                            Mark(Next(front, d));
                }
                break;
            case Kind.Observer:
                Set(key, "powered_bit", info.On ? 0 : 1);
                if (!info.On)
                    Later(key, ObserverDelay);
                break;
            case Kind.Target:
                _emitted.Remove(key);
                MarkAround(key, component: true);
                break;
            case Kind.Hook:
                _broken.Remove(key);
                UpdateHook(key, info);
                break;
            case Kind.Button: // one that was pressed when the server stopped
                Set(key, block.Name.EndsWith("lightning_rod") ? "powered_bit" : "button_pressed_bit", 0);
                break;
            case Kind.Lamp:
                if (info.On && !_power.ContainsKey(key))
                    Rename(key, "redstone_lamp");
                break;
            case Kind.Dispenser:
                var (x, y, z) = At(key);
                server.OnRedstoneActivated(world, x, y, z, block);
                break;
            case Kind.Piston:
                MovePiston(key, block, info);
                break;
        }
    }

    private void FlipTorch(long key, Info info)
    {
        var powered = Input(key, info.Dir, dust: true) > 0;
        if (info.On != powered)
            return;
        if (!info.On)
        {
            Rename(key, "redstone_torch");
            return;
        }
        // Burnout: too many flips in 3 seconds and it stays off for a while. It also bounds the fastest torch loops.
        if (!_torchFlips.TryGetValue(key, out var flips))
            _torchFlips[key] = flips = [];
        flips.RemoveAll(t => t < server.CurrentTick - BurnoutWindow);
        flips.Add(server.CurrentTick);
        Rename(key, "unlit_redstone_torch");
        if (flips.Count < BurnoutFlips)
            return;
        flips.Clear();
        Later(key, BurnoutRest); // one pending change per block: nothing relights it before
        var (x, y, z) = At(key);
        Send(x, z, Packets.LevelEvent(1004, x, y, z, 0)); // fizz
    }

    private int SideInput(long key, Info info, bool onlyDiodes)
    {
        var power = 0;
        for (var d = 2; d < 6; d++)
        {
            if (d >> 1 == info.Dir >> 1)
                continue;
            var from = Next(key, d);
            var side = InfoAt(from);
            if (side.Kind is Kind.Repeater or Kind.Comparator || !onlyDiodes && side.Kind is Kind.Wire or Kind.Block)
                power = Math.Max(power, side.Kind == Kind.Wire ? side.Level : Weak(side, from, d ^ 1));
        }
        return power;
    }

    private int ComparatorLevel(long key, Info info)
    {
        var rear = Next(key, info.Dir);
        var input = Input(key, info.Dir, dust: true);
        if (Fill(rear) is { } fill)
            input = fill;
        else if (input < 15 && InfoAt(rear).Conducts && Fill(Next(rear, info.Dir)) is { } behind)
            input = behind;
        var side = SideInput(key, info, onlyDiodes: false);
        return info.Subtract ? Math.Max(0, input - side) : input >= side ? input : 0;
    }

    // How full the container at key is: 0 empty, 1 to 15 otherwise; null when there is none.
    private int? Fill(long key)
    {
        var (x, y, z) = At(key);
        if (BedrokiaServer.MachineLevel(world, x, y, z) is { } level)
            return level;
        if ((world.GetBlockEntity(x, y, z)?.Items ?? (InfoAt(key).Kind == Kind.Detector ? _carried.GetValueOrDefault(key) : null)) is not { } items)
            return null;
        var full = 0.0;
        foreach (var stack in items.Slots)
            if (stack is not null)
                full += (double)stack.Count / stack.MaxCount;
        return full > 0 ? 1 + (int)(full / items.Size * 14) : 0;
    }

    // --- Wire ---

    private readonly Dictionary<long, int> _levels = [];
    private readonly Queue<(long Key, int Old)> _falling = new();
    private readonly List<long> _raise = [];
    private readonly List<long>[] _byLevel = [.. Enumerable.Range(0, 16).Select(_ => new List<long>())];

    private int WireLevel(long key) => _levels.TryGetValue(key, out var level) ? level : InfoAt(key).Level;

    // Power from anything but wire.
    private int WireSource(long key)
    {
        var power = 0;
        for (var d = 0; d < 6 && power < 15; d++)
            power = Math.Max(power, Input(key, d, dust: false));
        return power;
    }

    // The wires linked to the one at key: beside it, one up when nothing solid is above it, one down when its side is open.
    private int Links(long key, Span<long> links)
    {
        var count = 0;
        var open = !InfoAt(Next(key, 1)).Conducts;
        for (var d = 2; d < 6; d++)
        {
            var side = Next(key, d);
            var info = InfoAt(side);
            if (info.Kind == Kind.Wire)
                links[count++] = side;
            var up = Next(side, 1);
            if (open && InfoAt(up).Kind == Kind.Wire)
                links[count++] = up;
            var down = Next(side, 0);
            if (!info.Conducts && InfoAt(down).Kind == Kind.Wire)
                links[count++] = down;
        }
        return count;
    }

    /// <summary>
    /// Settles the wires around one whose power may have changed, as light engines do: first take away what came from
    /// it, then spread again from what is left. Only wires within 15 blocks along the wire are touched, however long it
    /// is, and each one is set (and sent) once instead of counting down.
    /// </summary>
    private void UpdateWire(long key, int now)
    {
        Span<long> links = stackalloc long[12];
        var want = WireSource(key);
        for (int i = 0, n = Links(key, links); i < n; i++)
            want = Math.Max(want, InfoAt(links[i]).Level - 1);
        if (want == now)
            return;
        _levels.Clear();
        _raise.Clear();
        _raise.Add(key);
        _levels[key] = 0;
        if (want < now)
            _falling.Enqueue((key, now));
        while (_falling.TryDequeue(out var from))
        {
            _work++;
            for (int i = 0, n = Links(from.Key, links); i < n; i++)
            {
                var level = WireLevel(links[i]);
                if (level > 0 && level < from.Old)
                {
                    _levels[links[i]] = 0;
                    _falling.Enqueue((links[i], level));
                }
                if (level > 0)
                    _raise.Add(links[i]);
            }
        }
        foreach (var wire in _raise)
        {
            var level = Math.Max(WireLevel(wire), wire == key && want > now ? want : WireSource(wire));
            _levels[wire] = level;
            _byLevel[level].Add(wire);
        }
        for (var level = 15; level > 1; level--)
        {
            var wires = _byLevel[level];
            for (var w = 0; w < wires.Count; w++)
            {
                if (_levels[wires[w]] != level)
                    continue; // reached by a stronger one since
                _work++;
                for (int i = 0, n = Links(wires[w], links); i < n; i++)
                    if (WireLevel(links[i]) < level - 1)
                    {
                        _levels[links[i]] = level - 1;
                        _byLevel[level - 1].Add(links[i]);
                    }
            }
        }
        foreach (var wires in _byLevel)
            wires.Clear();
        _powerOnly = true;
        try
        {
            foreach (var (wire, level) in _levels)
                if (Block(wire) is { } block && Of(block) is { Kind: Kind.Wire } info && info.Level != level && Allowed(wire, info.Level, level) is { } allowed)
                    Set(wire, "redstone_signal", allowed);
        }
        finally
        {
            _powerOnly = false;
        }
    }

    // --- Consumers ---

    private void UpdateConsumer(long key, BlockType block, Info info)
    {
        var (x, y, z) = At(key);
        // Both halves of a door count as one block, the lower one.
        long? otherHalf = null;
        if (info.Kind == Kind.Openable && BlockPlacement.OtherHalf(block, x, y, z) is { } half && world.GetBlock(half.X, half.Y, half.Z)?.Name == block.Name)
        {
            otherHalf = Key(half.X, half.Y, half.Z);
            if (half.Y < y)
                (key, otherHalf) = (otherHalf.Value, key);
        }
        var power = Received(key);
        if (otherHalf is { } other)
            power = Math.Max(power, Received(other));
        var old = _power.GetValueOrDefault(key);
        if (power != old)
        {
            if (Allowed(key, old, power) is not { } allowed)
                return;
            power = allowed;
            if (power > 0)
                _power[key] = power;
            else
                _power.Remove(key);
        }
        bool on = power > 0, was = old > 0;
        switch (info.Kind)
        {
            case Kind.Lamp:
                if (on && !info.On)
                    Rename(key, "lit_redstone_lamp");
                else if (!on && info.On)
                    Later(key, LampOffDelay);
                break;
            case Kind.Openable:
                // Hands open wooden doors too: only a change of power moves them. Iron ones follow the power.
                if (on == info.On || on == was && !block.Name.Contains("iron_"))
                    break;
                Set(key, "open_bit", on ? 1 : 0);
                if (otherHalf is { } upper)
                    Set(upper, "open_bit", on ? 1 : 0);
                Send(x, z, Packets.LevelEvent(1003, x, y, z, 0));
                break;
            case Kind.Tnt:
                if (!on)
                    break;
                server.SetBlockAndUpdate(x, y, z, Blocks.Air, world);
                server.PrimeTnt(x, y, z, world: world);
                break;
            case Kind.Note:
                if (on && !was && block.Name == "minecraft:bell")
                    server.RingBell(world, x, y, z);
                else if (on && !was)
                    PlayNote(x, y, z);
                break;
            case Kind.Rail:
                if (on != was) // its source also held the rails along the track
                    for (var end = 0; end < 2; end++)
                        foreach (var rail in Track(key, block.Name, end))
                            Enqueue(rail);
                var carried = on || Track(key, block.Name, 0).Any(r => Received(r) > 0) || Track(key, block.Name, 1).Any(r => Received(r) > 0);
                if (carried != info.On)
                    Set(key, "rail_data_bit", carried ? 1 : 0);
                break;
            case Kind.Dispenser:
                if (on != info.On)
                    Set(key, "triggered_bit", on ? 1 : 0);
                if (on && !info.On)
                    Later(key, DispenserDelay);
                break;
            case Kind.Hopper:
                if (on != info.On)
                    Set(key, "toggle_bit", on ? 1 : 0);
                break;
            case Kind.Shelf:
                if (on == info.On)
                    break;
                Set(key, "powered_bit", on ? 1 : 0);
                server.PlaySound(on ? "block.shelf.activate" : "block.shelf.deactivate", x + 0.5, y + 0.5, z + 0.5, world);
                break;
            case Kind.Bulb:
                if (on == info.On)
                    break;
                if (on)
                    Set(key, "lit", Convert.ToInt32(block.States["lit"]) == 0 ? 1 : 0);
                Set(key, "powered_bit", on ? 1 : 0);
                break;
        }
    }

    // The rails of the same kind that follow this one through one of its ends: power runs along 8 of them.
    private IEnumerable<long> Track(long key, string name, int end)
    {
        var (x, y, z) = At(key);
        if (world.GetBlock(x, y, z) is not { } rail || !Rails.IsRail(rail))
            yield break;
        var exit = Rails.Exits(Rails.Shape(rail))[end];
        for (var i = 0; i < 8; i++)
        {
            (x, y, z) = (x + exit.X, y + exit.Y, z + exit.Z);
            if (world.GetBlock(x, y, z)?.Name != name && world.GetBlock(x, --y, z)?.Name != name) // the next one may go down
                yield break;
            _work++;
            yield return Key(x, y, z);
            if (world.GetBlock(x, y, z) is not { } next)
                yield break;
            var exits = Rails.Exits(Rails.Shape(next));
            var back = (-exit.X, -exit.Z);
            if (exits.All(e => (e.X, e.Z) != back))
                yield break; // it crosses this track
            exit = exits.First(e => (e.X, e.Z) != back);
        }
    }

    // --- What entities press: plates, string, detector rails; and activator rails ---

    private readonly Dictionary<long, long> _pressed = []; // and when each one pops back
    private readonly Dictionary<long, int> _steppedOn = [];
    private readonly Dictionary<long, Inventory> _carried = []; // detector rails: what the minecart on them carries, until they pop back

    // Looks at the blocks entities are in, never at the plates of the world.
    // ponytail: the column under an entity's centre, not its whole box.
    private void TickPlates()
    {
        if (server.CurrentTick % 2 != 0)
            return;
        _steppedOn.Clear();
        foreach (var player in server.PlayersList)
            if (player.IsInGame && player.World == world && !player.Dead && player.GameMode != Core.GameMode.Spectator)
                Press(player.Position.X, player.Position.Y - BedrockConnection.EyeHeight, player.Position.Z, 1.8);
        foreach (var mob in server.Mobs.All)
            if (mob.World == world && !mob.Dead)
                Press(mob.X, mob.Y, mob.Z, mob.Height);
        foreach (var item in world.DroppedItems.All)
            Press(item.X, item.Y, item.Z, 0.25, item: true);
        List<BedrockConnection>? thrownOut = null;
        List<(Entities.Vehicle Cart, BlockPos Rail, bool On)>? activated = null;
        foreach (var cart in server.Vehicles.All)
        {
            if (cart.World != world || !cart.IsMinecart)
                continue;
            var key = Key((int)Math.Floor(cart.X), (int)Math.Floor(cart.Y + 0.01), (int)Math.Floor(cart.Z));
            var rail = Block(key);
            if (Of(rail).Kind == Kind.Detector)
            {
                _steppedOn[key] = 1;
                var read = _carried.Remove(key);
                if (cart.Items is { } items)
                    _carried[key] = items;
                if (read || cart.Items is not null)
                    ContainerChanged(Pos(key).X, Pos(key).Y, Pos(key).Z);
            }
            if (rail?.Name != "minecraft:activator_rail")
            {
                cart.Activator = null;
                continue;
            }
            var on = Of(rail).On;
            (activated ??= []).Add((cart, Pos(key), on));
            if (on && cart.Rider is { } rider)
                (thrownOut ??= []).Add(rider);
        }
        foreach (var (cart, at, on) in activated ?? [])
            server.Vehicles.OnActivatorRail(cart, at, on);
        foreach (var rider in thrownOut ?? [])
            server.Vehicles.Dismount(rider);

        foreach (var (key, weight) in _steppedOn)
            if (Block(key) is { } block)
            {
                bool heavy = block.Name.Contains("heavy_weighted"), light = block.Name.Contains("light_weighted");
                Hold(key, block, heavy ? Math.Min(15, (weight + 9) / 10) : light ? Math.Min(15, weight) : 15);
                _pressed[key] = server.CurrentTick + (Of(block).Kind == Kind.Tripwire ? 2 : heavy || light ? 10 : 20);
            }
        foreach (var (key, until) in _pressed)
            if (until <= server.CurrentTick && Block(key) is var block)
            {
                _pressed.Remove(key);
                if (block is not null)
                    Hold(key, block, 0);
                if (_carried.Remove(key))
                    ContainerChanged(Pos(key).X, Pos(key).Y, Pos(key).Z);
            }
    }

    private void Press(double x, double y, double z, double height, bool item = false)
    {
        int bx = (int)Math.Floor(x), feet = (int)Math.Floor(y + 0.01), bz = (int)Math.Floor(z);
        for (var by = feet; by <= (int)Math.Floor(y + height); by++)
        {
            if (world.GetBlock(bx, by, bz) is not { } block)
                return;
            var kind = Of(block).Kind;
            if (kind != Kind.Tripwire && (kind != Kind.Plate || by != feet
                    || item && block.Name is "minecraft:stone_pressure_plate" or "minecraft:polished_blackstone_pressure_plate" && item)) // those feel no items
                continue;
            var key = Key(bx, by, bz);
            _steppedOn[key] = _steppedOn.GetValueOrDefault(key) + 1;
        }
    }

    private void Hold(long key, BlockType block, int signal)
    {
        var info = Of(block);
        if (info.Level == signal)
            return;
        var (x, y, z) = At(key);
        switch (info.Kind)
        {
            case Kind.Plate:
                Set(key, "redstone_signal", signal);
                if (info.Level == 0 || signal == 0)
                    Send(x, z, Packets.LevelEvent(1000, x, y, z, 0)); // click
                break;
            case Kind.Detector:
                Set(key, "rail_data_bit", signal > 0 ? 1 : 0);
                break;
            case Kind.Tripwire:
                if (!server.Events.HasTripwire || server.Events.OnTripwire(new TripwireEvent(null, 0, new BlockPos(x, y, z), signal > 0)))
                    Set(key, "powered_bit", signal > 0 ? 1 : 0);
                break;
        }
    }

    // --- Tripwire: two hooks facing each other, 1 to 40 strings between them ---

    private const int MaxStrings = 40, BrokenStringPulse = 10;
    private readonly HashSet<long> _broken = []; // hooks going off because their string was broken

    // The first block after the strings that start beside key, and those strings.
    private (long End, List<long> Strings) Follow(long key, int d)
    {
        var strings = new List<long>();
        for (var at = Next(key, d); ; at = Next(at, d))
        {
            if (strings.Count == MaxStrings || InfoAt(at).Kind != Kind.Tripwire)
                return (at, strings);
            strings.Add(at);
            _work++;
        }
    }

    // A hook holds on to the block on its Dir and looks the other way.
    private bool HookTowards(long key, int d) => InfoAt(key) is { Kind: Kind.Hook } hook && hook.Dir == d;

    private List<long> HooksAround(long key)
    {
        var hooks = new List<long>();
        for (var d = 2; d < 6; d++)
            if (Follow(key, d).End is var end && HookTowards(end, d))
                hooks.Add(end);
        return hooks;
    }

    private void StringBroke(long key)
    {
        foreach (var hook in HooksAround(key))
        {
            _broken.Add(hook);
            Enqueue(hook);
            Later(hook, BrokenStringPulse);
        }
    }

    private void UpdateHook(long key, Info info)
    {
        var (end, strings) = Follow(key, info.Dir ^ 1);
        var attached = strings.Count > 0 && HookTowards(end, info.Dir ^ 1);
        var on = _broken.Contains(key) || attached && strings.Any(s => InfoAt(s) is { On: true, Locked: false });
        Set(key, "attached_bit", attached ? 1 : 0);
        foreach (var s in strings)
            Set(s, "attached_bit", attached ? 1 : 0);
        if (on != info.On)
            Set(key, "powered_bit", on ? 1 : 0);
    }

    // --- Daylight detectors: once a second ---

    private readonly HashSet<long> _sensors = [];

    private void TickSensors()
    {
        foreach (var key in _sensors)
        {
            var (x, y, z) = At(key);
            if (((x ^ y ^ z) + server.CurrentTick) % 20 != 0 || Block(key) is not { } block) // not all on the same tick
                continue;
            if (Of(block).Kind != Kind.Daylight)
                _sensors.Remove(key);
            else
                Set(key, "redstone_signal", world.Dimension != 0 ? 0 : Daylight(world.Time, OpenSky(x, y, z), block.Name.EndsWith("_inverted")));
        }
    }

    // ponytail: open sky or nothing: the server keeps no light, so no half light at the edge of a roof, and no weather.
    private bool OpenSky(int x, int y, int z)
    {
        for (var above = y + 1; above <= Chunk.MaxY; above++)
            if (world.GetBlock(x, above, z) is { IsAir: false } block && BlockPhysics.IsSolid(block) && !block.Name.Contains("glass"))
                return false;
        return true;
    }

    /// <summary>
    /// Signal of a daylight detector in clear weather: sky light 15 less up to 11 at night, weakened by the height of
    /// the sun (checked against the table of the Minecraft wiki); inverted, 15 less that sky light.
    /// </summary>
    internal static int Daylight(long time, bool openSky, bool inverted)
    {
        var day = (time % 24000 / 24000.0 + 0.75) % 1;
        var turn = (day * 2 + 0.5 - Math.Cos(day * Math.PI) / 2) / 3;
        var angle = turn * 2 * Math.PI;
        var dark = (int)((1 - (0.5 + 2 * Math.Clamp(Math.Cos(angle), -0.25, 0.25))) * 11);
        var light = openSky ? 15 - dark : 0;
        if (inverted)
            return 15 - light;
        angle += ((angle < Math.PI ? 0 : 2 * Math.PI) - angle) * 0.2;
        return Math.Clamp((int)Math.Round(light * Math.Cos(angle), MidpointRounding.AwayFromZero), 0, 15);
    }

    // --- Targets and trapped chests: their level is not in their block ---

    private readonly Dictionary<long, int> _emitted = [];

    /// <summary>A projectile landed at <paramref name="at"/>: a target there gives 1 to 15, the most in its middle.</summary>
    internal void Hit(System.Numerics.Vector3 at, System.Numerics.Vector3 velocity, bool arrow)
    {
        var (x, y, z) = ((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z));
        var key = Key(x, y, z);
        if (InfoAt(key).Kind != Kind.Target)
            return;
        // It is a little inside already: back along its flight to the first face it came through.
        float[] local = [at.X - x, at.Y - y, at.Z - z], speed = [velocity.X, velocity.Y, velocity.Z];
        var back = float.PositiveInfinity;
        var face = 1;
        for (var axis = 0; axis < 3; axis++)
            if (speed[axis] != 0 && (local[axis] - (speed[axis] > 0 ? 0 : 1)) / speed[axis] is var since && since < back)
                (back, face) = (since, axis);
        var off = 0.0;
        for (var axis = 0; axis < 3; axis++)
            if (axis != face)
                off = Math.Max(off, Math.Abs(local[axis] - (float.IsFinite(back) ? speed[axis] * back : 0) - 0.5));
        _emitted[key] = Math.Clamp((int)Math.Ceiling(15 * (0.5 - off) / 0.5), 1, 15);
        MarkAround(key, component: true);
        Later(key, arrow ? 20 : 8);
    }

    /// <summary><paramref name="count"/> players now look into the trapped chest at (x, y, z): its power.</summary>
    internal void TrappedChestViewers(int x, int y, int z, int count) => Emit(x, y, z, count);

    /// <summary>The power given by a block whose state does not hold it (trapped chest, sculk sensor).</summary>
    internal void Emit(int x, int y, int z, int count)
    {
        var key = Key(x, y, z);
        if (count > 0)
            _emitted[key] = Math.Min(15, count);
        else
            _emitted.Remove(key);
        MarkAround(key, component: true);
    }

    // --- Note blocks (Dragonfly block/note.go) ---

    /// <summary>A click: one note higher (25 of them), and it plays. False when a block above keeps it silent.</summary>
    internal bool TuneNote(int x, int y, int z, BedrockConnection? player = null)
    {
        if (world.GetBlock(x, y + 1, z) is not { IsAir: true })
            return false;
        if (world.GetBlockEntity(x, y, z) is not { } entity)
            world.SetBlockEntity(x, y, z, entity = BlockEntity.For(world.GetBlock(x, y, z)!)!);
        entity.Data["note"] = (byte)((Pitch(x, y, z) + 1) % 25);
        if (world.LoadedChunk(x >> 4, z >> 4) is { } chunk)
            chunk.Dirty = true;
        PlayNote(x, y, z, player);
        return true;
    }

    private int Pitch(int x, int y, int z) => world.GetBlockEntity(x, y, z)?.Data.GetValueOrDefault("note") is byte note ? note : 0;

    private void PlayNote(int x, int y, int z, BedrockConnection? player = null)
    {
        if (world.GetBlock(x, y + 1, z) is not { IsAir: true })
            return;
        var below = world.GetBlock(x, y - 1, z);
        int instrument = Instrument(below), pitch = Pitch(x, y, z);
        var trumpet = BedrokiaServer.Trumpet(below);
        if (server.Events.HasNotePlay)
        {
            var ev = new NotePlayEvent(player, new BlockPos(x, y, z), instrument, pitch);
            if (!server.Events.OnNotePlay(ev))
                return;
            if (ev.Instrument != instrument)
                trumpet = null; // a plugin chose another one
            (instrument, pitch) = (ev.Instrument, ev.Pitch);
        }
        // ponytail: the numbers of the trumpets are not known, so they play by name, and plugins see the instrument of stone.
        Send(x, z, trumpet is null ? BedrockConnection.LevelSound("note", x + 0.5f, y + 0.5f, z + 0.5f, instrument << 8 | pitch)
            : BedrokiaServer.SoundPacket(trumpet, x + 0.5, y + 0.5, z + 0.5, 1, MathF.Pow(2, (pitch - 12) / 12f)));
        Send(x, z, new BedrockWriter().VarUInt32(26).VarInt32(x).VarInt32(y).VarInt32(z).VarInt32(instrument).VarInt32(pitch).ToArray()); // BlockEvent: the note particle
    }

    // Numbers and blocks from Dragonfly (sound/instrument.go, Instrument() of each block).
    internal static int Instrument(BlockType? below)
    {
        if (below is null || below.IsAir)
            return 0; // piano
        var name = below.Name["minecraft:".Length..];
        return name switch
        {
            "gold_block" => 6, "packed_ice" => 8, "bone_block" => 9, "iron_block" => 10, "soul_sand" => 11, "pumpkin" => 12, "emerald_block" => 13,
            "hay_block" => 14, "glowstone" => 15, "clay" or "honeycomb_block" => 5,
            "sand" or "red_sand" or "gravel" => 2,
            "beacon" or "sea_lantern" => 3,
            _ when name.StartsWith("infested_") => 5,
            _ when name.EndsWith("_wool") => 7,
            _ when name.EndsWith("concrete_powder") => 2,
            _ when name.Contains("glass") => 3,
            _ => DropRules.EffectiveTool(below) switch { "axe" => 4, "pickaxe" => 1, _ => 0 }, // wood, stone
        };
    }

    // --- Chunks coming and going ---

    // Components beside a chunk that is not loaded, by that chunk: they would read its power as none, so they wait for it.
    private readonly Dictionary<long, HashSet<long>> _frozen = [];

    private bool Freeze(long key)
    {
        var (x, _, z) = At(key);
        for (var i = 0; i < 5; i++)
        {
            var (cx, cz) = i switch { 0 => (x, z), 1 => (x - 2, z), 2 => (x + 2, z), 3 => (x, z - 2), _ => (x, z + 2) };
            (cx, cz) = (cx >> 4, cz >> 4);
            if (world.LoadedChunk(cx, cz) is not null)
                continue;
            var chunk = World.ChunkKey(cx, cz);
            if (!_frozen.TryGetValue(chunk, out var waiting))
                _frozen[chunk] = waiting = [];
            waiting.Add(key);
            return true;
        }
        return false;
    }

    /// <summary>The blocks of a chunk just read that may have been waiting for a tick when it was saved (any thread).</summary>
    internal static int[] Waiting(Chunk chunk)
    {
        var found = new List<int>();
        for (var section = 0; section < Chunk.Sections; section++)
        {
            if (chunk.SectionEmpty(section))
                continue;
            for (var i = section << 12; i < (section + 1) << 12; i++)
            {
                int x = i & 15, z = i >> 4 & 15;
                var block = chunk.GetBlock(x, Chunk.MinY + (i >> 8), z);
                if (BedrokiaServer.IsFollowed(block))
                    found.Add(i);
                var info = Of(block);
                if (info.Kind is Kind.Torch or Kind.Repeater or Kind.Comparator or Kind.Daylight or Kind.Piston
                    || info.Kind == Kind.Wire && (x is 0 or 15 || z is 0 or 15)
                    || info.On && info.Kind is not (Kind.None or Kind.Block or Kind.Lever or Kind.Wire))
                    found.Add(i);
            }
        }
        return [.. found];
    }

    private void WakeChunks()
    {
        for (var n = Math.Min(world.Arrived.Count, 32); n > 0 && world.Arrived.TryDequeue(out var arrived); n--)
        {
            if (world.LoadedChunk(arrived.X, arrived.Z) is null)
            {
                world.Arrived.Enqueue(arrived); // announced a moment before it is ready
                continue;
            }
            foreach (var i in arrived.Waiting)
                Wake(Key(arrived.X * 16 + (i & 15), Chunk.MinY + (i >> 8), arrived.Z * 16 + (i >> 4 & 15)));
            if (_frozen.Remove(World.ChunkKey(arrived.X, arrived.Z), out var frozen))
                foreach (var key in frozen)
                    Wake(key);
        }
    }

    private void Wake(long key)
    {
        var info = InfoAt(key);
        if (Block(key) is { } block && BedrokiaServer.IsFollowed(block) && At(key) is var (x, y, z))
            server.Watch(world, x, y, z);
        switch (info.Kind)
        {
            case Kind.Daylight:
                _sensors.Add(key);
                break;
            case Kind.Observer when info.On:
                Later(key, ObserverDelay);
                break;
            case Kind.Button when info.On:
                Later(key, 20);
                break;
            case Kind.Plate or Kind.Detector or Kind.Tripwire when info.On:
                _pressed[key] = server.CurrentTick + 20;
                break;
            case Kind.Openable when info.On && Received(key) is var power and > 0:
                _power[key] = power; // it was opened by power: it closes with it
                break;
            case Kind.Wire:
                Enqueue(key);
                MarkAround(key, component: true);
                break;
            default:
                if (info.Receives)
                    Enqueue(key);
                break;
        }
    }
}

public sealed partial class BedrokiaServer
{
    /// <summary>Lit TNT whose box touches one of <paramref name="cells"/> goes along with the piston that filled them.</summary>
    internal void PushTnt(World world, IReadOnlyCollection<BlockPos> cells, int dx, int dy, int dz)
    {
        foreach (var tnt in _tnt)
            if (tnt.World == world && cells.Any(c => Redstone.Touches(c, tnt.X, tnt.Y, tnt.Z, TntHalf, TntHeight)))
                (tnt.X, tnt.Y, tnt.Z) = (tnt.X + dx, tnt.Y + dy, tnt.Z + dz);
    }
}
