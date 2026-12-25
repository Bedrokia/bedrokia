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

using System.Diagnostics;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Xunit.Abstractions;

namespace Bedrokia.Tests;

/// <summary>Redstone: power, wire, repeaters, comparators, torches, what they drive, pistons, and the cost of it all.</summary>
public class RedstoneTests(ITestOutputHelper output)
{
    private const int Y = 150;
    private static readonly string[] Cardinals = ["", "", "north", "south", "west", "east"];

    private static BedrokiaServer Arena(int chunks = 1)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        for (var cx = -1; cx <= chunks; cx++) // the chunks around too: components beside a missing one wait for it
        for (var cz = -1; cz <= chunks; cz++)
            server.World.GetChunkAsync(cx, cz).GetAwaiter().GetResult();
        for (var x = 0; x < chunks * 16; x++)
        for (var z = 0; z < chunks * 16; z++)
        {
            server.World.SetBlock(x, Y - 1, z, Blocks.Stone);
            for (var y = Y; y < Y + 5; y++)
                server.World.SetBlock(x, y, z, Blocks.Air);
        }
        return server;
    }

    private static BlockType B(string name, params (string Key, object Value)[] states)
    {
        var block = Blocks.ByName(name)!;
        // The first state of a block is any of them: start from all zeros.
        foreach (var (key, value) in block.States)
            if (value is int or byte)
                block = block.WithState(key, value is byte ? (object)(byte)0 : 0);
        foreach (var (key, value) in states)
            block = block.WithState(key, value);
        return block;
    }

    private static Chunk Load(Task<Chunk> chunk) => chunk.GetAwaiter().GetResult();
    private static BlockType Repeater(int from, int delay = 0) => B("unpowered_repeater", ("minecraft:cardinal_direction", Cardinals[from]), ("repeater_delay", delay));
    private static BlockType Lever(bool on) => B("lever", ("lever_direction", "up_north_south"), ("open_bit", (byte)(on ? 1 : 0)));

    private static void Put(BedrokiaServer s, int x, int y, int z, BlockType block) => s.SetBlockAndUpdate(x, y, z, block);
    private static string Name(BedrokiaServer s, int x, int y, int z) => s.World.GetBlock(x, y, z)!.Name["minecraft:".Length..];
    private static int State(BedrokiaServer s, int x, int y, int z, string key) => Convert.ToInt32(s.World.GetBlock(x, y, z)!.States[key]);
    private static int Signal(BedrokiaServer s, int x, int z, int y = Y) => State(s, x, y, z, "redstone_signal");

    private static void Ticks(BedrokiaServer s, int n)
    {
        for (var i = 0; i < n; i++)
            s.Tick();
    }

    [Fact]
    public void Wire_loses_one_level_a_block_and_goes_out_with_its_source()
    {
        var s = Arena(2);
        for (var x = 1; x <= 18; x++)
            Put(s, x, Y, 5, B("redstone_wire"));
        Put(s, 0, Y, 5, Lever(true));
        Ticks(s, 1);
        for (var x = 1; x <= 18; x++)
            Assert.Equal(Math.Max(0, 16 - x), Signal(s, x, 5));
        Put(s, 10, Y, 6, B("redstone_block")); // a second source in the middle keeps its own part
        Ticks(s, 1);
        Put(s, 0, Y, 5, Lever(false));
        Ticks(s, 1);
        Assert.Equal((6, 15, 7), (Signal(s, 1, 5), Signal(s, 10, 5), Signal(s, 18, 5)));
        Put(s, 10, Y, 6, Blocks.Air);
        Ticks(s, 1);
        Assert.All(Enumerable.Range(1, 18), x => Assert.Equal(0, Signal(s, x, 5)));
    }

    [Fact]
    public void Wire_climbs_a_block_unless_something_solid_cuts_it()
    {
        var s = Arena();
        Put(s, 1, Y, 5, Lever(true));
        Put(s, 2, Y, 5, B("redstone_wire"));
        Put(s, 3, Y, 5, Blocks.Stone);
        Put(s, 3, Y + 1, 5, B("redstone_wire"));
        Ticks(s, 1);
        Assert.Equal(14, Signal(s, 3, 5, Y + 1));
        Put(s, 2, Y + 1, 5, Blocks.Stone);
        Ticks(s, 1);
        Assert.Equal(0, Signal(s, 3, 5, Y + 1));
    }

    [Fact]
    public void Strong_power_crosses_a_block_to_wire_dust_only_to_mechanisms()
    {
        var s = Arena();
        // The lever stands on the stone: strong power, wire beside the stone is lit.
        Put(s, 3, Y, 5, Blocks.Stone);
        Put(s, 3, Y + 1, 5, Lever(true));
        Put(s, 4, Y, 5, B("redstone_wire"));
        // Dust running into a stone: the lamp behind it lights, the dust behind it does not.
        Put(s, 5, Y, 5, Blocks.Stone);
        Put(s, 6, Y, 5, B("redstone_lamp"));
        Put(s, 5, Y, 6, B("redstone_wire"));
        Ticks(s, 2);
        Assert.Equal(15, Signal(s, 4, 5));
        Assert.Equal("lit_redstone_lamp", Name(s, 6, Y, 5));
        Assert.Equal(15, Redstone.PowerAt(s.World, 6, Y, 5));
        Assert.Equal(0, Signal(s, 5, 6));
        Put(s, 3, Y + 1, 5, Lever(false));
        Ticks(s, 3);
        Assert.Equal("lit_redstone_lamp", Name(s, 6, Y, 5)); // goes out 4 ticks later
        Ticks(s, 3);
        Assert.Equal("redstone_lamp", Name(s, 6, Y, 5));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(3, 8)]
    public void Repeater_waits_its_delay_and_gives_full_power(int setting, int delay)
    {
        var s = Arena();
        Put(s, 3, Y, 5, Repeater(from: 4, setting));
        Put(s, 4, Y, 5, B("redstone_wire"));
        Put(s, 2, Y, 5, Lever(true));
        Ticks(s, delay); // the lever is seen on the first tick, the delay runs from there
        Assert.Equal("unpowered_repeater", Name(s, 3, Y, 5));
        Ticks(s, 1);
        Assert.Equal("powered_repeater", Name(s, 3, Y, 5));
        Assert.Equal(15, Signal(s, 4, 5));
    }

    [Fact]
    public void Repeater_is_locked_from_its_side()
    {
        var s = Arena();
        Put(s, 3, Y, 5, Repeater(from: 4));
        Put(s, 3, Y, 6, Repeater(from: 3)); // points north, into its side
        Put(s, 3, Y, 7, Lever(true));
        Ticks(s, 6);
        Assert.Equal(1, State(s, 3, Y, 5, "locked"));
        Put(s, 2, Y, 5, Lever(true));
        Ticks(s, 10);
        Assert.Equal("unpowered_repeater", Name(s, 3, Y, 5));
        Put(s, 3, Y, 7, Lever(false));
        Ticks(s, 10);
        Assert.Equal("powered_repeater", Name(s, 3, Y, 5));
    }

    [Fact]
    public void Comparator_compares_subtracts_and_reads_containers()
    {
        var s = Arena();
        var comparator = B("unpowered_comparator", ("minecraft:cardinal_direction", "west"));
        for (var x = 1; x <= 5; x++)
            Put(s, x, Y, 5, B("redstone_wire"));
        Put(s, 0, Y, 5, Lever(true)); // 11 at x = 5
        Put(s, 6, Y, 5, comparator);
        Put(s, 7, Y, 5, B("redstone_wire"));
        for (var z = 6; z <= 13; z++)
            Put(s, 6, Y, z, B("redstone_wire"));
        Put(s, 6, Y, 14, Lever(true)); // 8 at z = 6, on its side
        Ticks(s, 6);
        Assert.Equal((11, 8, 11), (Signal(s, 5, 5), Signal(s, 6, 6), Signal(s, 7, 5)));
        Put(s, 6, Y, 5, s.World.GetBlock(6, Y, 5)!.WithState("output_subtract_bit", (byte)1));
        Ticks(s, 6);
        Assert.Equal(3, Signal(s, 7, 5));
        Put(s, 1, Y, 5, Blocks.Air);
        Ticks(s, 6);
        Assert.Equal(("unpowered_comparator", 0), (Name(s, 6, Y, 5), Signal(s, 7, 5)));

        s = Arena();
        Put(s, 3, Y, 5, B("chest"));
        var chest = BlockEntity.For(s.World.GetBlock(3, Y, 5)!)!;
        s.World.SetBlockEntity(3, Y, 5, chest);
        Put(s, 4, Y, 5, comparator);
        Put(s, 5, Y, 5, B("redstone_wire"));
        Ticks(s, 6);
        Assert.Equal(0, Signal(s, 5, 5));
        for (var i = 0; i < chest.Items!.Size; i++)
            chest.Items[i] = new ItemStack(Items.ByName("minecraft:stone")!, 64);
        s.World.Redstone!.ContainerChanged(3, Y, 5);
        Ticks(s, 6);
        Assert.Equal(15, Signal(s, 5, 5));
        Put(s, 4, Y, 6, B("redstone_block"));
        Put(s, 4, Y, 5, s.World.GetBlock(4, Y, 5)!.WithState("output_subtract_bit", (byte)1));
        Ticks(s, 6);
        Assert.Equal(0, Signal(s, 5, 5)); // 15 - 15
    }

    [Fact]
    public void Torch_inverts_and_a_short_loop_burns_it_out()
    {
        var s = Arena();
        Put(s, 3, Y, 5, Blocks.Stone);
        Put(s, 4, Y, 5, B("redstone_torch", ("torch_facing_direction", "west")));
        Ticks(s, 4);
        Assert.Equal("redstone_torch", Name(s, 4, Y, 5));
        Put(s, 3, Y + 1, 5, Lever(true));
        Ticks(s, 4);
        Assert.Equal("unlit_redstone_torch", Name(s, 4, Y, 5));
        Put(s, 3, Y + 1, 5, Blocks.Air);
        // The torch powers the dust that runs back over its own block.
        Put(s, 4, Y + 1, 5, Blocks.Stone);
        Put(s, 3, Y + 1, 5, B("redstone_wire"));
        var flips = 0;
        for (var (i, last) = (0, ""); i < 150; i++)
        {
            s.Tick();
            if (Name(s, 4, Y, 5) != last)
                (last, flips) = (Name(s, 4, Y, 5), flips + 1);
        }
        Assert.InRange(flips, 10, 20);
        Assert.Equal("unlit_redstone_torch", Name(s, 4, Y, 5));
    }

    [Fact]
    public void Doors_open_with_power_tnt_lights_and_the_event_can_refuse()
    {
        var s = Arena();
        var door = B("iron_door", ("minecraft:cardinal_direction", "north"));
        Put(s, 3, Y, 5, door);
        Put(s, 3, Y + 1, 5, door.WithState("upper_block_bit", (byte)1));
        Put(s, 2, Y, 5, Lever(true));
        Ticks(s, 1);
        Assert.Equal((1, 1), (State(s, 3, Y, 5, "open_bit"), State(s, 3, Y + 1, 5, "open_bit")));
        Put(s, 2, Y, 5, Lever(false));
        Ticks(s, 1);
        Assert.Equal((0, 0), (State(s, 3, Y, 5, "open_bit"), State(s, 3, Y + 1, 5, "open_bit")));
        // A trapdoor opened by hand stays open when something unrelated changes beside it.
        Put(s, 8, Y, 5, B("trapdoor", ("open_bit", (byte)1)));
        Put(s, 9, Y, 5, Blocks.Stone);
        Ticks(s, 2);
        Assert.Equal(1, State(s, 8, Y, 5, "open_bit"));

        Put(s, 5, Y, 9, B("tnt"));
        Action<Bedrokia.Server.Events.RedstonePowerEvent> refuse = e => e.Cancel();
        s.Events.RedstonePower += refuse;
        Put(s, 6, Y, 9, Lever(true));
        Ticks(s, 1);
        Assert.Equal("tnt", Name(s, 5, Y, 9));
        s.Events.RedstonePower -= refuse;
        Put(s, 6, Y, 9, Lever(false));
        Put(s, 6, Y, 9, Lever(true));
        Ticks(s, 1);
        Assert.Equal("air", Name(s, 5, Y, 9));
        Assert.Equal(1, s.PrimedTntCount);
    }

    [Fact]
    public void Powered_rails_carry_power_eight_rails_away()
    {
        var s = Arena();
        for (var x = 1; x <= 12; x++)
            Put(s, x, Y, 5, B("golden_rail", ("rail_direction", 1)));
        Put(s, 1, Y, 6, Lever(true));
        Ticks(s, 1);
        Assert.Equal((1, 0), (State(s, 9, Y, 5, "rail_data_bit"), State(s, 10, Y, 5, "rail_data_bit")));
        Put(s, 1, Y, 6, Lever(false));
        Ticks(s, 1);
        Assert.All(Enumerable.Range(1, 12), x => Assert.Equal(0, State(s, x, Y, 5, "rail_data_bit")));
    }

    [Fact]
    public void Observer_pulses_and_a_dropped_item_presses_a_wooden_plate()
    {
        var s = Arena();
        Put(s, 3, Y, 5, B("observer", ("minecraft:facing_direction", "west")));
        Put(s, 4, Y, 5, B("redstone_wire"));
        Ticks(s, 6);
        Put(s, 2, Y, 5, Blocks.Stone);
        Ticks(s, 3);
        Assert.Equal(15, Signal(s, 4, 5));
        Ticks(s, 4);
        Assert.Equal(0, Signal(s, 4, 5));

        Put(s, 8, Y, 8, B("wooden_pressure_plate"));
        s.DropItem(new ItemStack(Items.ByName("minecraft:stone")!, 1), 8.5f, Y + 0.1f, 8.5f, (0, 0, 0));
        Ticks(s, 10);
        Assert.Equal(15, Signal(s, 8, 8));
        s.ClearDroppedItems();
        Ticks(s, 25);
        Assert.Equal(0, Signal(s, 8, 8));
    }

    // Bedrock value 4 pushes east (horizontal pistons store the opposite side).
    [Theory]
    [InlineData(12, true)]
    [InlineData(13, false)]
    public void Piston_pushes_twelve_blocks_at_most(int count, bool moves)
    {
        var s = Arena(2);
        Put(s, 2, Y, 5, B("piston", ("facing_direction", 4)));
        for (var i = 0; i < count; i++)
            Put(s, 3 + i, Y, 5, i == 0 ? Blocks.Dirt : Blocks.Stone);
        Put(s, 1, Y, 5, Lever(true));
        Ticks(s, 5);
        Assert.Equal(moves ? "piston_arm_collision" : "dirt", Name(s, 3, Y, 5));
        Assert.Equal(moves ? "stone" : "air", Name(s, 3 + count, Y, 5));
    }

    [Fact]
    public void Sticky_piston_pulls_back_slime_drags_and_containers_hold()
    {
        var s = Arena();
        Put(s, 2, Y + 2, 5, B("sticky_piston", ("facing_direction", 4)));
        Put(s, 3, Y + 2, 5, B("slime"));
        Put(s, 3, Y + 3, 5, Blocks.Dirt);
        Put(s, 1, Y + 2, 5, Lever(true)); // two blocks up: slime would drag the floor too
        Ticks(s, 5);
        Assert.Equal(("slime", "dirt"), (Name(s, 4, Y + 2, 5), Name(s, 4, Y + 3, 5)));
        Put(s, 1, Y + 2, 5, Lever(false));
        Ticks(s, 5);
        Assert.Equal(("slime", "dirt", "air"), (Name(s, 3, Y + 2, 5), Name(s, 3, Y + 3, 5), Name(s, 4, Y + 2, 5)));

        Put(s, 2, Y, 9, B("piston", ("facing_direction", 4)));
        Put(s, 3, Y, 9, B("chest"));
        Put(s, 1, Y, 9, Lever(true));
        Ticks(s, 5);
        Assert.Equal("chest", Name(s, 3, Y, 9));
        Put(s, 3, Y, 9, Blocks.Air);
        Ticks(s, 5);
        Assert.Equal("piston_arm_collision", Name(s, 3, Y, 9));
        Put(s, 2, Y, 9, Blocks.Air); // the arm goes with its piston
        Assert.Equal("air", Name(s, 3, Y, 9));
    }

    [Theory] // table of the Minecraft wiki, a tick before a change of level
    [InlineData(18000, 0)]
    [InlineData(22331, 1)]
    [InlineData(23300, 4)]
    [InlineData(0, 7)]
    [InlineData(934, 10)]
    [InlineData(2443, 12)]
    [InlineData(6000, 15)]
    [InlineData(8824, 14)]
    [InlineData(12930, 3)]
    [InlineData(13669, 1)]
    public void Daylight_follows_the_sun(int time, int signal) => Assert.Equal(signal, Redstone.Daylight(time, openSky: true, inverted: false));

    [Fact]
    public void Inverted_daylight_gives_11_at_midnight_and_15_under_a_roof()
    {
        Assert.Equal(11, Redstone.Daylight(18000, openSky: true, inverted: true));
        Assert.Equal(15, Redstone.Daylight(6000, openSky: false, inverted: true));
        var s = Arena();
        s.World.Time = 6000;
        Put(s, 5, Y, 5, B("daylight_detector"));
        for (var y = Y + 1; y < 320; y++)
            s.World.SetBlock(5, y, 5, Blocks.Air);
        Ticks(s, 21);
        Assert.Equal(15, Signal(s, 5, 5));
    }

    [Fact]
    public void Tripwire_sets_off_both_hooks_and_a_broken_string_too()
    {
        var s = Arena();
        Put(s, 2, Y, 5, B("tripwire_hook", ("direction", 3))); // looks east
        Put(s, 6, Y, 5, B("tripwire_hook", ("direction", 1)));
        for (var x = 3; x <= 5; x++)
            Put(s, x, Y, 5, B("trip_wire"));
        Ticks(s, 2);
        Assert.Equal((1, 1, 1), (State(s, 2, Y, 5, "attached_bit"), State(s, 6, Y, 5, "attached_bit"), State(s, 4, Y, 5, "attached_bit")));
        s.DropItem(new ItemStack(Items.ByName("minecraft:stone")!, 1), 4.5f, Y + 0.1f, 5.5f, (0, 0, 0));
        Ticks(s, 6);
        Assert.Equal((1, 1), (State(s, 2, Y, 5, "powered_bit"), State(s, 6, Y, 5, "powered_bit")));
        s.ClearDroppedItems();
        Ticks(s, 6);
        Assert.Equal(0, State(s, 2, Y, 5, "powered_bit"));
        Put(s, 4, Y, 5, Blocks.Air);
        Ticks(s, 2);
        Assert.Equal((1, 0), (State(s, 2, Y, 5, "powered_bit"), State(s, 2, Y, 5, "attached_bit")));
        Ticks(s, 12);
        Assert.Equal(0, State(s, 2, Y, 5, "powered_bit"));
    }

    [Fact]
    public void Targets_and_trapped_chests_give_power()
    {
        var s = Arena();
        Put(s, 5, Y, 5, B("target"));
        Put(s, 6, Y, 5, B("redstone_wire"));
        s.World.Redstone!.Hit(new(5.1f, Y + 0.5f, 5.5f), new(1, 0, 0), arrow: true);
        Ticks(s, 1);
        Assert.Equal(15, Signal(s, 6, 5));
        Ticks(s, 21);
        Assert.Equal(0, Signal(s, 6, 5));
        s.World.Redstone!.Hit(new(5.1f, Y + 0.95f, 5.5f), new(1, 0, 0), arrow: false);
        Ticks(s, 1);
        Assert.Equal(2, Signal(s, 6, 5));

        Put(s, 9, Y, 9, B("trapped_chest"));
        Put(s, 10, Y, 9, B("redstone_wire"));
        s.World.Redstone!.TrappedChestViewers(9, Y, 9, 2);
        Ticks(s, 1);
        Assert.Equal(2, Signal(s, 10, 9));
        s.World.Redstone!.TrappedChestViewers(9, Y, 9, 0);
        Ticks(s, 1);
        Assert.Equal(0, Signal(s, 10, 9));
    }

    [Fact]
    public void Note_blocks_are_tuned_and_carried_by_pistons_which_push_items()
    {
        var s = Arena();
        Put(s, 3, Y, 5, B("noteblock"));
        Assert.True(s.World.Redstone!.TuneNote(3, Y, 5));
        Assert.True(s.World.Redstone!.TuneNote(3, Y, 5));
        Assert.Equal((4, 1, 6, 0), (Redstone.Instrument(Blocks.OakPlanks), Redstone.Instrument(Blocks.Stone), Redstone.Instrument(B("gold_block")), Redstone.Instrument(Blocks.Dirt)));
        Put(s, 2, Y, 5, B("piston", ("facing_direction", 4)));
        s.DropItem(new ItemStack(Items.ByName("minecraft:stone")!, 1), 4.5f, Y + 0.1f, 5.5f, (0, 0, 0));
        Put(s, 1, Y, 5, Lever(true));
        Ticks(s, 6);
        Assert.Equal("noteblock", Name(s, 4, Y, 5));
        Assert.Equal((byte)2, s.World.GetBlockEntity(4, Y, 5)!.Data["note"]);
        Assert.Equal((byte)2, s.World.GetBlockEntity(2, Y, 5)!.Data["State"]); // out, for those who come later
        Assert.InRange(s.World.DroppedItems.All.Single().X, 5.4f, 5.6f);
    }

    [Fact]
    public void A_minecart_presses_a_detector_rail()
    {
        var s = Arena();
        Put(s, 5, Y, 5, B("detector_rail", ("rail_direction", 1)));
        Put(s, 5, Y, 6, B("redstone_wire"));
        s.Vehicles.Place("minecart", s.World, 5.5, Y, 5.5, 0);
        Ticks(s, 4);
        Assert.Equal(15, Signal(s, 5, 6));
    }

    [Fact]
    public void What_hangs_on_a_block_falls_with_it()
    {
        var s = Arena();
        Put(s, 5, Y, 5, Blocks.Stone);
        Put(s, 6, Y, 5, B("redstone_torch", ("torch_facing_direction", "west")));
        Put(s, 4, Y, 5, B("stone_button", ("facing_direction", 4)));
        Put(s, 5, Y, 6, B("redstone_torch", ("torch_facing_direction", "east"))); // held by another block
        Put(s, 5, Y, 5, Blocks.Air);
        Assert.Equal(("air", "air", "redstone_torch"), (Name(s, 6, Y, 5), Name(s, 4, Y, 5), Name(s, 5, Y, 6)));
    }

    [Fact]
    public void A_clock_goes_on_after_a_restart()
    {
        var s = Arena();
        var wire = B("redstone_wire");
        foreach (var (x, z) in new[] { (4, 5), (6, 5), (4, 6), (6, 6) })
            Put(s, x, Y, z, wire);
        Put(s, 5, Y, 5, Repeater(from: 4));
        Put(s, 5, Y, 6, Repeater(from: 5));
        Ticks(s, 4);
        Put(s, 4, Y, 5, B("redstone_block"));
        Ticks(s, 2);
        Put(s, 4, Y, 5, wire);
        Ticks(s, 11);
        Assert.True(Flips(s) > 4);
        s.World.Save();

        var again = new BedrokiaServer(s.Config, new Logger(LogLevel.Error, null));
        again.InitWorldForTesting();
        for (var cx = -1; cx <= 1; cx++)
        for (var cz = -1; cz <= 1; cz++)
            Load(again.World.GetChunkAsync(cx, cz));
        Assert.True(Flips(again) > 4, "the clock stopped");

        static int Flips(BedrokiaServer server)
        {
            var flips = 0;
            for (var i = 0; i < 40; i++)
            {
                var before = Name(server, 5, Y, 5);
                server.Tick();
                flips += before != Name(server, 5, Y, 5) ? 1 : 0;
            }
            return flips;
        }
    }

    // A torch clock at (1..3, 1): returns how often its torch changed in n ticks.
    private static int Flips(BedrokiaServer s, int n, int x, int z)
    {
        var (flips, last) = (0, Name(s, x, Y, z));
        for (var i = 0; i < n; i++)
        {
            s.Tick();
            if (Name(s, x, Y, z) is var now && now != last)
                (flips, last) = (flips + 1, now);
        }
        return flips;
    }

    private static void Clock(BedrokiaServer s)
    {
        // Two repeaters in a ring of wire, started by a pulse.
        Put(s, 2, Y, 1, Repeater(4, 1));
        Put(s, 2, Y, 3, Repeater(5, 1));
        foreach (var (x, z) in new[] { (1, 1), (3, 1), (3, 2), (3, 3), (1, 3), (1, 2) })
            Put(s, x, Y, z, B("redstone_wire"));
        Put(s, 0, Y, 1, B("redstone_block"));
        Ticks(s, 3);
        Put(s, 0, Y, 1, Blocks.Air);
    }

    [Fact]
    public void A_machine_sleeps_without_a_player_and_goes_on_when_one_comes_back()
    {
        var s = Arena();
        Clock(s);
        Assert.True(Flips(s, 40, 2, 1) > 4, "the clock does not run");
        s.LimitRedstone = true;
        Ticks(s, 25);
        Assert.Equal(0, Flips(s, 200, 2, 1));
        Assert.True(s.World.Redstone!.Asleep(0, 0));
        s.LimitRedstone = false;
        Ticks(s, 25);
        Assert.True(Flips(s, 40, 2, 1) > 4, "the clock lost its pulse");
    }

    [Fact]
    public void A_chunk_over_its_limit_slows_down_and_the_others_do_not()
    {
        var s = Arena();
        s.Config.RedstoneDistance = 0;
        Clock(s);
        var free = Flips(s, 200, 2, 1);
        s.Config.RedstoneChunkLimit = 30;
        s.LimitRedstone = true;
        Ticks(s, 20);
        var slowed = Flips(s, 200, 2, 1);
        output.WriteLine($"{free} flips without a limit, {slowed} with");
        Assert.InRange(slowed, 1, free / 2);
        // A lever and a lamp in another chunk answer at once.
        s.World.SetBlock(-5, Y - 1, 5, Blocks.Stone);
        Put(s, -5, Y, 5, B("redstone_lamp"));
        Put(s, -5, Y + 1, 5, B("redstone_block"));
        Ticks(s, 2);
        Assert.Equal("lit_redstone_lamp", Name(s, -5, Y, 5));
        s.Config.RedstoneChunkLimit = 0;
        Ticks(s, 25);
        Assert.InRange(Flips(s, 200, 2, 1), free - 6, free + 6);
    }

    [Fact]
    public void A_dropper_keeps_its_items_when_the_ground_is_full()
    {
        var s = Arena();
        s.Config.DroppedItemsPerChunk = 3;
        Put(s, 5, Y, 5, B("dropper", ("facing_direction", 1)));
        var box = new BlockEntity("Dropper", 9);
        box.Items![0] = ItemStack.Of("minecraft:stone", 10);
        s.World.SetBlockEntity(5, Y, 5, box);
        for (var i = 0; i < 3; i++)
            s.DropItem(ItemStack.Of(new[] { "minecraft:dirt", "minecraft:sand", "minecraft:stick" }[i])!, 2 + i * 4, Y + 1, 12);
        s.OnRedstoneActivated(s.World, 5, Y, 5, s.World.GetBlock(5, Y, 5)!);
        Assert.Equal(10, box.Items[0]!.Count);
        s.Config.DroppedItemsPerChunk = 4;
        s.OnRedstoneActivated(s.World, 5, Y, 5, s.World.GetBlock(5, Y, 5)!);
        Assert.Equal(9, box.Items[0]!.Count);
    }

    [Fact]
    public void Large_networks_and_hundreds_of_clocks_stay_bounded()
    {
        var s = Arena(5);
        var wire = B("redstone_wire");
        var laid = Stopwatch.StartNew();
        for (var x = 0; x < 80; x++)
        for (var z = 0; z < 80; z++)
            Put(s, x, Y, z, wire);
        Ticks(s, 3);
        output.WriteLine($"6400 wires laid in {laid.Elapsed.TotalMilliseconds:F0} ms, backlog {s.World.Redstone!.Backlog}");
        var worst = 0.0;
        for (var i = 0; i < 40; i++)
        {
            Put(s, 40, Y + 1, 40, i % 2 == 0 ? Lever(true) : Blocks.Air);
            Put(s, 40, Y, 40, i % 2 == 0 ? B("redstone_block") : wire);
            var t = Stopwatch.GetTimestamp();
            s.World.Redstone.Tick();
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        output.WriteLine($"toggling a source in that field: worst tick {worst:F2} ms");

        s = Arena(5);
        // 400 clocks: two repeaters in a ring of dust, one pulse running round.
        var clocks = 0;
        for (var x = 0; x + 3 < 80; x += 4)
        for (var z = 0; z + 3 < 80; z += 4, clocks++)
        {
            Put(s, x, Y, z, wire);
            Put(s, x + 2, Y, z, wire);
            Put(s, x, Y, z + 1, wire);
            Put(s, x + 2, Y, z + 1, wire);
            Put(s, x + 1, Y, z, Repeater(from: 4));
            Put(s, x + 1, Y, z + 1, Repeater(from: 5));
        }
        Ticks(s, 10);
        for (var x = 0; x + 3 < 80; x += 4)
        for (var z = 0; z + 3 < 80; z += 4)
            Put(s, x, Y, z, B("redstone_block"));
        Ticks(s, 2);
        for (var x = 0; x + 3 < 80; x += 4)
        for (var z = 0; z + 3 < 80; z += 4)
            Put(s, x, Y, z, wire);
        Ticks(s, 20);
        double total = 0, max = 0;
        var changes = 0;
        for (var i = 0; i < 200; i++)
        {
            var before = Name(s, 1, Y, 0);
            s.Tick();
            changes += before != Name(s, 1, Y, 0) ? 1 : 0;
            var t = Stopwatch.GetTimestamp();
            s.World.Redstone!.Tick(); // what is left of the same tick, and the cost of an idle one
            max = Math.Max(max, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        output.WriteLine($"idle engine tick: {max:F3} ms at worst");
        max = 0;
        for (var i = 0; i < 200; i++)
        {
            var t = Stopwatch.GetTimestamp();
            s.Tick();
            var ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            (total, max) = (total + ms, Math.Max(max, ms));
        }
        output.WriteLine($"{clocks} clocks: whole server tick {total / 200:F2} ms on average, {max:F2} at worst; {changes} flips of the first in 200 ticks");
        Assert.True(changes > 20, "the clocks stopped");
        Assert.Equal(0, s.World.Redstone!.Backlog);
    }
}
