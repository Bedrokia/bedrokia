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

/// <summary>Worlds opened and closed while the server runs, beside the main one and its Nether.</summary>
public sealed partial class BedrokiaServer
{
    // "Arena" and "arena" are one folder there: opened twice, they would overwrite each other.
    private static readonly StringComparison FolderNames = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>The folder of a world in the worlds directory; for the Nether, the name of the world it belongs to.</summary>
    internal string NameOf(World world) => Path.GetFileName((world == Nether ? World : world).Folder);

    /// <summary>The open world of that name (never the Nether), or null.</summary>
    public World? WorldByName(string name) => _worlds.FirstOrDefault(w => w != Nether && NameOf(w).Equals(name, FolderNames));

    /// <summary>The world a player's saved position is in; null when it is not open.</summary>
    internal World? WorldOf(PlayerData saved) => saved.World is null || WorldByName(saved.World) == World ? WorldOf(saved.Dimension) : WorldByName(saved.World);

    /// <summary>The world whose sun and spawn apply: the main one for its Nether and for the console.</summary>
    internal World Overworld(World? world) => world is null || world == Nether ? World : world;

    /// <summary>Tells every player in game the time of the world they are in.</summary>
    internal void BroadcastTime() => ForEachInGame(p => p.Send(Packets.SetTime((int)(Overworld(p.World).Time % int.MaxValue))));

    /// <summary>
    /// Opens the existing world <paramref name="name"/> of the worlds directory, or returns it if it is open. Game
    /// thread. It is not opened again by itself at the next start.
    /// </summary>
    /// <exception cref="ArgumentException">Not a plain folder name.</exception>
    /// <exception cref="DirectoryNotFoundException">There is no such world.</exception>
    /// <exception cref="InvalidDataException">Its level.json is corrupt.</exception>
    public World LoadWorld(string name)
    {
        if (name is "" or "." or ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new ArgumentException($"'{name}' is not a world name.", nameof(name));
        if (WorldByName(name) is { } open)
            return open;
        var folder = Path.Combine(Config.WorldsDirectory, name);
        if (!File.Exists(Path.Combine(folder, "level.json")))
            throw new DirectoryNotFoundException($"There is no world '{name}'.");
        var world = World.OpenOrCreate(folder);
        Attach(world);
        Logger.Info($"World '{name}' opened.");
        if (Events.HasWorldLoad)
            Events.OnWorldLoad(new WorldLoadEvent(world));
        return world;
    }

    /// <summary>
    /// Closes a world of <see cref="LoadWorld"/>: its players go to the spawn of the main world, it is saved, and
    /// its folder is free once this returns. False for the main world, its Nether and a world that is not open.
    /// Items on the ground are lost, as when the server stops. Game thread.
    /// </summary>
    /// <exception cref="IOException">It could not be saved: it stays open.</exception>
    public bool UnloadWorld(World world)
    {
        if (world == World || world == Nether || !_worlds.Contains(world))
            return false;
        var (x, y, z) = World.Spawn;
        foreach (var player in _players.Where(p => p.World == world).ToList())
        {
            if (player.IsInGame && !player.Dead)
                player.ChangeDimension(World, x + 0.5f, y, z + 0.5f);
            if (player.World != world)
                continue;
            // On the death screen, or still joining: it comes back at the spawn.
            player.Disconnect("This world was closed, please join again.", DisconnectReason.Unknown);
            OnConnectionClosed(player, "World closed.");
        }

        if (Events.HasWorldSave) Events.OnWorldSave(new WorldSaveEvent(world));
        Mobs.Save(world);
        Vehicles.Save(world);
        Decorations.Save(world);
        Maps.Forget(world);
        world.Save(wait: true);

        _worlds = [.. _worlds.Where(w => w != world)];
        foreach (var player in _players.Where(p => p.Riding is Vehicle v && v.World == world || p.Riding is Mob m && m.World == world))
            player.Riding = null; // a plugin kept it from getting off
        Mobs.Forget(world);
        Vehicles.Forget(world);
        Decorations.Forget(world);
        Projectiles.Forget(world);
        foreach (var npc in Npcs.All.Where(n => n.World == world).ToList())
            Npcs.Remove(npc);
        foreach (var entity in CustomEntities.All.Where(e => e.World == world).ToList())
            CustomEntities.Remove(entity);
        _rockets.RemoveAll(r => r.World == world);
        _tnt.RemoveAll(t => t.World == world);
        _leafChecks.RemoveAll(c => c.World == world);
        _leafQueued.RemoveWhere(c => c.Item1 == world);
        _activeFurnaces.RemoveWhere(f => f.World == world);
        _followed.RemoveWhere(f => f.World == world);
        _geysers.RemoveAll(g => g.World == world);
        _burning.RemoveWhere(b => b.Item1 == world);
        foreach (var at in _playing.Keys.Where(k => k.Item1 == world).ToList())
            _playing.Remove(at);
        foreach (var at in _playlistSlots.Keys.Where(k => k.Item1 == world).ToList())
            _playlistSlots.Remove(at);
        foreach (var at in _obsidianHits.Keys.Where(k => k.Item1 == world).ToList())
            _obsidianHits.Remove(at);
        Logger.Info($"World '{NameOf(world)}' closed.");
        return true;
    }

    /// <summary>What is shown to a whole world without a list of viewers: lit TNT, fireworks, falling blocks, items in the air.</summary>
    internal IEnumerable<long> LooseEntities(World world) =>
        _tnt.Where(t => t.World == world).Select(t => t.Id)
            .Concat(_rockets.Where(r => r.World == world).Select(r => r.Id))
            .Concat(world.FallingBlocks.Ids)
            .Concat(world.ShownItems.Keys);
}
