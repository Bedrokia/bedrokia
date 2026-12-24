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
using Bedrokia.Server.Game;

namespace Bedrokia.Server;

/// <summary>A single chest right above a jukebox is its playlist: its discs play in the order of their slots, over and over (26.70, Minecraft wiki).</summary>
public sealed partial class BedrokiaServer
{
    // The chest slot the playing record came from; none for one put in by hand.
    // ponytail: not saved. After a restart, or when its chunk was unloaded as a record ended, the jukebox waits until its chest changes.
    private readonly Dictionary<(World, int, int, int), int> _playlistSlots = [];

    private static Inventory? Playlist(World world, int x, int y, int z) =>
        world.GetBlock(x, y, z) is { } chest && (chest.Name is "minecraft:chest" or "minecraft:trapped_chest" || chest.Name.EndsWith("copper_chest"))
        && world.GetBlockEntity(x, y, z) is { } entity && World.PairOf(entity, y) is null ? entity.Items : null;

    /// <summary>The contents of the container at (x, y, z) changed: a silent jukebox under it starts, once the change is over.</summary>
    internal void PlaylistChanged(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y - 1, z)?.Name == "minecraft:jukebox")
            Schedule(1, () => NextRecord(world, x, y - 1, z, -1));
    }

    // A silent jukebox gives its record back to the chest above and plays the one after slot <after> (-1: the first).
    private void NextRecord(World world, int x, int y, int z, int after)
    {
        if (_playing.ContainsKey((world, x, y, z)) || world.GetBlock(x, y, z)?.Name != "minecraft:jukebox"
            || Playlist(world, x, y + 1, z) is not { } chest || MachineAt(world, x, y, z) is not { } box)
            return;
        var ended = ItemNbt.Read(box.Data.GetValueOrDefault("RecordItem"));
        var next = -1;
        for (var i = 1; i <= chest.Size && next < 0; i++)
            if (RecordOf(chest[(after + i) % chest.Size]) is not null)
                next = (after + i) % chest.Size;
        if (next < 0)
        {
            if (ended is null || after < 0)
                return;
            box.Data.Remove("RecordItem"); // the only disc: again
            if (InsertRecord(world, x, y, z, ended))
                _playlistSlots[(world, x, y, z)] = after;
            return;
        }
        var home = after >= 0 && chest[after] is null ? after : Enumerable.Range(0, chest.Size).Where(i => chest[i] is null).DefaultIfEmpty(-1).First();
        if (ended is not null && home < 0)
            return; // no room: it stays in the jukebox
        var disc = chest[next]!.Split(1);
        if (Events.HasItemTransfer && new ItemTransferEvent(new BlockPos(x, y + 1, z), new BlockPos(x, y, z), disc) is var ev
            && (!Events.OnItemTransfer(ev) || ev.Item != disc))
            return;
        if (ended is not null)
        {
            box.Data.Remove("RecordItem");
            chest[home] = ended;
        }
        if (InsertRecord(world, x, y, z, disc))
        {
            TakeOne(chest, next);
            _playlistSlots[(world, x, y, z)] = next;
        }
        ContainerChanged(world, x, y + 1, z);
    }
}
