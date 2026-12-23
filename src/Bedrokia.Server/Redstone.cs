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
/// <remarks>ponytail: pending delays and comparator levels are not saved: a clock stopped by a restart needs a touch.</remarks>
internal sealed partial class Redstone(BedrokiaServer server, World world)
{
    /// <summary>Steps (a component or a wire looked at) per world and tick: a few milliseconds.</summary>
    internal const int MaxWork = 8000;

    private const int LampOffDelay = 4, DispenserDelay = 4, TorchDelay = 2, ComparatorDelay = 2, ObserverDelay = 2;
    private const int BurnoutFlips = 8, BurnoutWindow = 60, BurnoutRest = 160;

    // --- What each block state is, worked out once per state ---

    private enum Kind : byte
    {
        None, Block, Lever, Button, Plate, Detector, Observer, // sources
        Wire, Torch, Repeater, Comparator,                     // they receive and emit
        Lamp, Openable, Tnt, Note, Rail, Dispenser, Hopper, Bulb, Piston, // they only receive
        Arm,
    }

    /// <param name="Dir">Towards the block it is attached to, reads, observes or pushes.</param>
    /// <param name="Level">Power given when it is a plain source, or the wire's signal.</param>
    /// <param name="Sides">Wire: bit d is set when it runs towards d.</param>
    private sealed record Info(Kind Kind, bool Conducts, int Dir = 0, int Level = 0, int Sides = 0, int Delay = 0, bool Subtract = false, bool Locked = false)
    {
        public bool On => Level > 0;
        public bool Receives => Kind is >= Kind.Wire and <= Kind.Piston;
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
            case "daylight_detector" or "daylight_detector_inverted": return new(Kind.Block, false, Level: Int("redstone_signal"));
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
            case "noteblock": return new(Kind.Note, true);
            case "golden_rail" or "activator_rail": return new(Kind.Rail, false, Level: On("rail_data_bit"));
            case "dispenser" or "dropper": return new(Kind.Dispenser, true, Level: On("triggered_bit"));
            case "hopper": return new(Kind.Hopper, false, Level: On("toggle_bit"));
            case "piston" or "sticky_piston": return new(Kind.Piston, false, Pushes());
            case "piston_arm_collision" or "sticky_piston_arm_collision": return new(Kind.Arm, false, Pushes());
        }
        if (name.EndsWith("_button"))
            return new(Kind.Button, false, Int("facing_direction") ^ 1, On("button_pressed_bit"));
        if (name.EndsWith("_pressure_plate"))
            return new(Kind.Plate, false, 0, Int("redstone_signal"));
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
        "lantern", "campfire", "_bars", "copper_chain", "lightning_rod", "sculk_s", "hanging_sign", "azalea", "amethyst_bud", "copper_grate",
        "golem_statue", "_shelf", "end_portal", "ice_crystal", "icicle", "spike", "dripstone", "_egg", "chorus", "heavy_core", "end_rod", "_pot",
    ];

    private static readonly HashSet<string> NotCubeNames =
    [
        "glowstone", "bed", "straw_bed", "mob_spawner", "trial_spawner", "vault", "farmland", "grass_path", "dirt_path", "ice", "frosted_ice", "brittle_ice",
        "cactus", "cake", "waterlily", "brewing_stand", "cocoa", "beacon", "slime", "honey_block", "border_block", "barrier", "conduit", "lectern", "grindstone",
        "stonecutter_block", "stonecutter", "bell", "composter", "big_dripleaf", "amethyst_cluster", "mangrove_roots", "pitcher_crop", "dried_ghast", "iron_chain",
        "shelf_mushroom", "compound_creator", "material_reducer", "element_constructor", "lab_table", "enchanting_table", "bamboo", "moving_block",
        "invisible_bedrock", "chemical_heat", "snow_layer",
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
            return Through(from, dust);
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
        Kind.Block or Kind.Lever or Kind.Button or Kind.Plate or Kind.Detector => info.Level,
        Kind.Wire => towards == 0 || (info.Sides >> towards & 1) != 0 ? info.Level : 0,
        Kind.Torch => towards != info.Dir ? info.Level : 0,
        Kind.Repeater or Kind.Observer => towards == (info.Dir ^ 1) ? info.Level : 0,
        Kind.Comparator => info.On && towards == (info.Dir ^ 1) ? _comparators.GetValueOrDefault(key, 15) : 0,
        _ => 0,
    };

    private int Strong(Info info, long key, int towards) => info.Kind switch
    {
        Kind.Lever or Kind.Button or Kind.Plate or Kind.Detector => towards == info.Dir ? info.Level : 0,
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
            if (was.Kind == Kind.Piston)
                RemoveArm(key, was);
            if (info.Kind == Kind.Piston)
                Later(key, PistonDelay); // it also tells the clients how it stands
        }
        if (info.Receives && !_powerOnly)
            Enqueue(key);
        var component = was.Kind != Kind.None || info.Kind != Kind.None;
        for (var d = 0; d < 6; d++)
        {
            var next = Next(key, d);
            var near = InfoAt(next);
            if (near.Kind == Kind.Observer && near.Dir == (d ^ 1) && !near.On)
                Later(next, ObserverDelay);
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
        TickPlates();
        _work = 0;
        while (_work < MaxWork && _later.TryPeek(out var key, out var when) && when.Due <= server.CurrentTick)
        {
            _later.Dequeue();
            _waiting.Remove(key);
            _work++;
            Due(key);
        }
        while (_work < MaxWork && _queue.TryDequeue(out var key))
        {
            _queued.Remove(key);
            _work++;
            Update(key);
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
        if (Block(key) is not { } block)
            return;
        var info = Of(block);
        switch (info.Kind)
        {
            case Kind.Wire:
                UpdateWire(key, info.Level);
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
        if (Block(key) is not { } block)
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
        if (world.GetBlockEntity(x, y, z)?.Items is not { } items)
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
                // ponytail: a wooden door powered across a restart stays open once, its last power is not saved.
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
                // ponytail: always the lowest harp note: note blocks store no pitch yet (it needs a block entity).
                if (on && !was && world.GetBlock(x, y + 1, z) is { IsAir: true })
                    Send(x, z, BedrockConnection.LevelSound("note", x + 0.5f, y + 0.5f, z + 0.5f, 0));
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

    // --- Pressure plates ---

    private readonly Dictionary<long, long> _plates = []; // pressed ones, and when they pop back
    private readonly Dictionary<long, int> _steppedOn = [];

    // Looks under the entities, never at the plates of the world.
    // ponytail: the block under an entity's centre, not its whole box.
    private void TickPlates()
    {
        if (server.CurrentTick % 2 != 0)
            return;
        _steppedOn.Clear();
        foreach (var player in server.PlayersList)
            if (player.IsInGame && player.World == world && !player.Dead && player.GameMode != Core.GameMode.Spectator)
                Press(player.Position.X, player.Position.Y - BedrockConnection.EyeHeight, player.Position.Z, item: false);
        foreach (var mob in server.Mobs.All)
            if (mob.World == world && !mob.Dead)
                Press(mob.X, mob.Y, mob.Z, item: false);
        foreach (var item in world.DroppedItems.All)
            Press(item.X, item.Y, item.Z, item: true);

        foreach (var (key, weight) in _steppedOn)
            if (Block(key) is { } plate)
            {
                bool heavy = plate.Name.Contains("heavy_weighted"), light = plate.Name.Contains("light_weighted");
                SetPlate(key, plate, heavy ? Math.Min(15, (weight + 9) / 10) : light ? Math.Min(15, weight) : 15);
                _plates[key] = server.CurrentTick + (heavy || light ? 10 : 20);
            }
        foreach (var (key, until) in _plates)
            if (until <= server.CurrentTick)
            {
                _plates.Remove(key);
                if (Block(key) is { } plate && Of(plate).Kind == Kind.Plate)
                    SetPlate(key, plate, 0);
            }
    }

    private void Press(double x, double y, double z, bool item)
    {
        int bx = (int)Math.Floor(x), by = (int)Math.Floor(y + 0.01), bz = (int)Math.Floor(z);
        if (world.GetBlock(bx, by, bz) is not { } plate || Of(plate).Kind != Kind.Plate)
            return;
        if (item && plate.Name is "minecraft:stone_pressure_plate" or "minecraft:polished_blackstone_pressure_plate")
            return; // stone ones only feel players and mobs
        var key = Key(bx, by, bz);
        _steppedOn[key] = _steppedOn.GetValueOrDefault(key) + 1;
    }

    private void SetPlate(long key, BlockType plate, int signal)
    {
        var old = Of(plate).Level;
        if (old == signal)
            return;
        Set(key, "redstone_signal", signal);
        if (old == 0 || signal == 0)
        {
            var (x, y, z) = At(key);
            Send(x, z, Packets.LevelEvent(1000, x, y, z, 0)); // click
        }
    }
}

public sealed partial class BedrokiaServer
{
    /// <summary>A dispenser or dropper got powered (4 ticks ago, as vanilla): it shoots or drops once.</summary>
    internal void OnRedstoneActivated(World world, int x, int y, int z, BlockType block)
    {
    }
}
