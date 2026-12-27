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

using System.Collections.Concurrent;
using System.Text.Json;
using Bedrokia.Server.Core;

namespace Bedrokia.Server.Game;

/// <summary>
/// The overworld: generated from a seed, only modified chunks are saved (one compressed file each).
/// Chunks are generated or loaded on the thread pool; block reads and writes happen on the game thread.
/// </summary>
/// <remarks>ponytail: one file per modified chunk; switch to region files if worlds grow past ~100k edited chunks.</remarks>
public sealed class World
{
    private const int MaxCachedChunks = 4096;

    private readonly string _directory;

    /// <summary>Folder of this world (level.json, chunks/, players/).</summary>
    public string Folder => _directory;
    private readonly ConcurrentDictionary<long, Lazy<Task<Chunk>>> _chunks = new();

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static long ChunkKey(int x, int z) => ((long)x << 32) | (uint)z;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static (int X, int Z) UnpackChunkKey(long key) => ((int)(key >> 32), (int)key);

    /// <summary>Number of cached chunks currently loaded in memory.</summary>
    public int LoadedChunkCount => _chunks.Count;

    private World(string directory, long seed, long time)
    {
        _directory = directory;
        Settings = WorldSettings.LoadOrCreate(directory);
        Generator = Settings.CreateGenerator(seed);
        Time = time;
        Directory.CreateDirectory(ChunkDirectory);
    }

    public IWorldGenerator Generator { get; }

    /// <summary>Bedrock dimension id: 0 overworld, 1 nether.</summary>
    public int Dimension => Generator is Generation.NetherGenerator ? 1 : 0;

    // Per-world simulation, set up by the server when it opens the world.
    public BedrokiaServer? Server { get; internal set; }
    public DroppedItems DroppedItems { get; internal set; } = null!;

    // Items shown still in the air (BedrokiaServer.ShowItem): sent to whoever joins or enters this world.
    internal readonly Dictionary<long, (ItemStack Stack, float X, float Y, float Z)> ShownItems = [];
    public Fluids Fluids { get; internal set; } = null!;
    internal Redstone? Redstone { get; set; }

    /// <summary>Chunks just loaded, with their blocks that may have been waiting for a redstone tick when they were saved.</summary>
    internal System.Collections.Concurrent.ConcurrentQueue<(int X, int Z, int[] Waiting)> Arrived { get; } = new();
    public Entities.FallingBlocks FallingBlocks { get; internal set; } = null!;

    /// <summary>Experience orbs lying in this world.</summary>
    public Entities.ExperienceOrbs ExperienceOrbs { get; internal set; } = null!;

    /// <summary>Spawns a custom entity in this world.</summary>
    public Custom.Entities.CustomEntityInstance? SpawnCustomEntity(string identifier, double x, double y, double z) =>
        Server?.CustomEntities.Spawn(identifier, this, x, y, z);

    /// <summary>Spawns a custom entity in this world (alias for SpawnCustomEntity).</summary>
    public Custom.Entities.CustomEntityInstance? SpawnEntity(string identifier, double x, double y, double z) =>
        SpawnCustomEntity(identifier, x, y, z);

    /// <summary>world.properties of this world (generator, day/night cycle).</summary>
    public WorldSettings Settings { get; }

    /// <summary>World time in ticks (0 = sunrise, 6000 = noon, 24000 = one day).</summary>
    private long _time;
    public long Time
    {
        get => _time;
        set
        {
            if (Server?.Events is { HasTimeChange: true } timeEvs)
            {
                var ev = new TimeChangeEvent(this, _time, value);
                if (!timeEvs.OnTimeChange(ev)) return;
                value = ev.NewTime;
            }
            _time = value;
        }
    }

    private (int X, int Y, int Z) _spawn;
    public (int X, int Y, int Z) Spawn
    {
        get => _spawn;
        set
        {
            if (Server?.Events is { HasSpawnChange: true } spawnEvs)
            {
                var ev = new SpawnChangeEvent(this, _spawn, value);
                if (!spawnEvs.OnSpawnChange(ev)) return;
                value = ev.NewSpawn;
            }
            _spawn = value;
        }
    }

    private string ChunkDirectory => Path.Combine(_directory, "chunks");
    private string LevelFile => Path.Combine(_directory, "level.json");

    private sealed record LevelData(long Seed, long Time, int SpawnX, int SpawnY, int SpawnZ, string? CreatedBy = null);

    /// <summary>Opens the world in <paramref name="directory"/>, creating it with a random seed if needed.</summary>
    /// <exception cref="InvalidDataException">level.json is corrupt.</exception>
    public static World OpenOrCreate(string directory, long? seed = null)
    {
        var levelFile = Path.Combine(directory, "level.json");
        if (File.Exists(levelFile))
        {
            LevelData data;
            try
            {
                data = JsonSerializer.Deserialize<LevelData>(File.ReadAllText(levelFile))
                       ?? throw new InvalidDataException($"{levelFile} is empty.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{levelFile}: {e.Message}", e);
            }
            return new World(directory, data.Seed, data.Time) { Spawn = (data.SpawnX, data.SpawnY, data.SpawnZ) };
        }

        var world = new World(directory, seed ?? Random.Shared.NextInt64(), 6000); // start at noon
        var (x, _, z) = world.Generator.FindSpawn();
        var chunk = world.Generator.Generate(x >> 4, z >> 4);
        world.Spawn = (x, chunk.Height(x & 15, z & 15) + 1, z);
        WriteAtomically(world.LevelFile, world.LevelBytes());
        return world;
    }

    /// <summary>Returns the chunk, loading it from disk or generating it in the background if needed.</summary>
    public Task<Chunk> GetChunkAsync(int x, int z) =>
        _chunks.GetOrAdd(ChunkKey(x, z), _ => new Lazy<Task<Chunk>>(() => Task.Run(() => LoadOrGenerateAsync(x, z)))).Value;

    // A player who joins asks for hundreds of chunks at once: generating them all in parallel took every core.
    // Half the cores generate; the rest keep the game running (disk loads are not limited).
    private static readonly SemaphoreSlim GenerationSlots = new(Math.Max(1, Environment.ProcessorCount / 2));

    // The last chunk looked up: block loops (collisions, light, maps, mobs) read the same chunk again and again.
    private sealed class CachedChunk(long key, Chunk chunk)
    {
        public readonly long Key = key;
        public readonly Chunk Chunk = chunk;
    }

    private CachedChunk? _lastChunk;

    /// <summary>The chunk if it is already in memory and ready, otherwise null.</summary>
    public Chunk? LoadedChunk(int x, int z)
    {
        var key = ChunkKey(x, z);
        if (_lastChunk is { } last && last.Key == key)
            return last.Chunk;
        if (!_chunks.TryGetValue(key, out var lazy) || !lazy.IsValueCreated || !lazy.Value.IsCompletedSuccessfully)
            return null;
        var chunk = lazy.Value.Result;
        _lastChunk = new CachedChunk(key, chunk);
        return chunk;
    }

    /// <summary>Block at a world position, or null when its chunk is not loaded.</summary>
    public BlockType? GetBlock(int x, int y, int z) => LoadedChunk(x >> 4, z >> 4)?.GetBlock(x & 15, y, z & 15);

    /// <summary>Sets a block in a loaded chunk; returns false if the chunk is not loaded.</summary>
    public bool SetBlock(int x, int y, int z, BlockType block)
    {
        var chunk = LoadedChunk(x >> 4, z >> 4);
        if (chunk is null || y is < Chunk.MinY or > Chunk.MaxY)
            return false;
        var old = chunk.GetBlock(x & 15, y, z & 15);
        chunk.SetBlock(x & 15, y, z & 15, block);
        chunk.Dirty = true;
        if (chunk.IsWaterlogged(x & 15, y, z & 15) && !Fluids.Waterloggable(block))
        {
            chunk.SetWaterlogged(x & 15, y, z & 15, false);
            Server?.WaterReleased(this, x, y, z);
        }
        // A block entity only lives with its block (furnace and lit furnace share one).
        if (chunk.GetBlockEntity(x & 15, y, z & 15) is { } entity && BlockEntity.For(block)?.Id != entity.Id)
        {
            Server?.PayFurnaceExperience(entity, x + 0.5, y + 0.5, z + 0.5, this);
            if (entity.Items is not null)
                Server?.CloseContainerFor((x, y, z), this);
            var pair = PairOf(entity, y);
            chunk.SetBlockEntity(x & 15, y, z & 15, null);
            Server?.SpillMachine(this, x, y, z, entity);
            if (pair is { } p && GetBlockEntity(p.X, p.Y, p.Z) is { } half) // the other half of a double chest is alone again
            {
                half.Data.Remove("pairx");
                half.Data.Remove("pairz");
                SetBlockEntity(p.X, p.Y, p.Z, half);
                Server?.BroadcastIn(this, BlockEntity.DataPacket(p.X, p.Y, p.Z, half));
            }
        }
        Redstone?.Changed(x, y, z, old, block); // here, so that every way to change a block counts
        return true;
    }

    /// <summary>The other half of a double chest, or null.</summary>
    internal static (int X, int Y, int Z)? PairOf(BlockEntity entity, int y) =>
        entity.Data.TryGetValue("pairx", out var x) && entity.Data.TryGetValue("pairz", out var z) ? (Convert.ToInt32(x), y, Convert.ToInt32(z)) : null;

    /// <summary>Where the container of a block is known by its viewers: the same for both halves of a double chest.</summary>
    internal (int X, int Y, int Z) ContainerAnchor(int x, int y, int z) =>
        GetBlockEntity(x, y, z) is { } entity && PairOf(entity, y) is { } pair && (pair.X, pair.Z).CompareTo((x, z)) < 0 ? pair : (x, y, z);

    /// <summary>What a container block holds, both halves of a double chest together; null for other blocks.</summary>
    public Inventory? ContainerItems(int x, int y, int z)
    {
        if (GetBlockEntity(x, y, z) is not { Items: { } items } entity)
            return null;
        if (PairOf(entity, y) is not { } pair || GetBlockEntity(pair.X, pair.Y, pair.Z)?.Items is not { } other || GetBlock(x, y, z) is not { } block)
            return items;
        // The first 27 slots are those of the half on the left of who looks at the front.
        var (rx, rz) = Right(block);
        return (x + rx, z + rz) == (pair.X, pair.Z) ? new Inventory(other, items) : new Inventory(items, other);
    }

    // Clockwise from where a chest faces (Dragonfly cube.Direction.RotateRight).
    private static (int X, int Z) Right(BlockType chest) => chest.States.GetValueOrDefault("minecraft:cardinal_direction") switch
    {
        "north" => (1, 0), "east" => (0, 1), "south" => (-1, 0), _ => (0, -1),
    };

    /// <summary>A chest was placed at (x, y, z): joins a lone chest beside it that faces the same way.</summary>
    internal void PairChest(int x, int y, int z)
    {
        if (GetBlock(x, y, z) is not { } block || GetBlockEntity(x, y, z) is not { Id: "Chest" } entity)
            return;
        var (rx, rz) = Right(block);
        foreach (var (ox, oz) in new[] { (x - rx, z - rz), (x + rx, z + rz) })
        {
            if (GetBlock(ox, y, oz) != block || GetBlockEntity(ox, y, oz) is not { } other || PairOf(other, y) is not null)
                continue;
            (entity.Data["pairx"], entity.Data["pairz"], other.Data["pairx"], other.Data["pairz"]) = (ox, oz, x, z);
            Server?.CloseContainerFor((ox, y, oz), this);
            SetBlockEntity(x, y, z, entity); // the cached chunk is stale
            SetBlockEntity(ox, y, oz, other);
            Server?.BroadcastIn(this, BlockEntity.DataPacket(ox, y, oz, other));
            Server?.BroadcastIn(this, BlockEntity.DataPacket(x, y, z, entity));
            return;
        }
    }

    /// <summary>A water source in the same place as the block.</summary>
    public bool IsWaterlogged(int x, int y, int z) => LoadedChunk(x >> 4, z >> 4)?.IsWaterlogged(x & 15, y, z & 15) == true;

    internal void SetWaterlogged(int x, int y, int z, bool water) => LoadedChunk(x >> 4, z >> 4)?.SetWaterlogged(x & 15, y, z & 15, water);

    /// <summary>The loaded chunks that hold hoppers.</summary>
    internal IEnumerable<Chunk> HopperChunks()
    {
        foreach (var (_, lazy) in _chunks)
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully && lazy.Value.Result is { HasHoppers: true } chunk)
                yield return chunk;
    }

    /// <summary>The loaded chunks that hold beacons, campfires or conduits.</summary>
    internal IEnumerable<Chunk> MachineChunks()
    {
        foreach (var (_, lazy) in _chunks)
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully && lazy.Value.Result is { Machines.Count: > 0 } chunk)
                yield return chunk;
    }

    public BlockEntity? GetBlockEntity(int x, int y, int z) => LoadedChunk(x >> 4, z >> 4)?.GetBlockEntity(x & 15, y, z & 15);

    public void SetBlockEntity(int x, int y, int z, BlockEntity? entity) => LoadedChunk(x >> 4, z >> 4)?.SetBlockEntity(x & 15, y, z & 15, entity);

    // The chunk, with its network batch already built: done here, on a pool thread, before the game sees the
    // chunk (no race), so the game thread only sends it.
    private async Task<Chunk> LoadOrGenerateAsync(int x, int z)
    {
        var chunk = await ReadOrGenerateAsync(x, z);
        chunk.NetworkBatch(Dimension);
        Arrived.Enqueue((x, z, Redstone.Waiting(chunk))); // looked through here, on the pool thread
        return chunk;
    }

    private async Task<Chunk> ReadOrGenerateAsync(int x, int z)
    {
        var file = ChunkFile(x, z);
        if (File.Exists(file))
        {
            try
            {
                var loadedChunk = Chunk.Deserialize(x, z, File.ReadAllBytes(file));
                if (Server?.Events is { HasChunkLoad: true } clEvs) clEvs.OnChunkLoad(new ChunkLoadEvent(this, loadedChunk));
                return loadedChunk;
            }
            catch (InvalidDataException)
            {
                // Keep the damaged file for inspection and regenerate rather than losing the whole server.
                File.Move(file, file + ".corrupt", overwrite: true);
            }
        }
        await GenerationSlots.WaitAsync();
        try
        {
            var chunk = Generator.Generate(x, z);
            if (Server?.Events is { HasChunkPopulate: true } events) events.OnChunkPopulate(new ChunkPopulateEvent(this, chunk));
            return chunk;
        }
        finally
        {
            GenerationSlots.Release();
        }
    }

    private string ChunkFile(int x, int z) => Path.Combine(ChunkDirectory, $"{x}.{z}.nxc");

    /// <summary>Writes every modified chunk and level.json. Game thread: snapshots, then writes files.</summary>
    /// <returns>Number of chunks written.</returns>
    // The saves, compressed and written one after the other, off the tick: an autosave of hundreds of chunks froze the
    // game for more than a second. The chunks are frozen during the tick, so what is written is a consistent copy.
    private Task _writes = Task.CompletedTask;
    private Exception? _writeError;

    /// <summary>
    /// Saves the changed chunks and level.json; the files are written in the background, or before returning with
    /// <paramref name="wait"/> (server stop). A failed background write is thrown by the next save, once that one is
    /// under way, and its chunks are saved again.
    /// </summary>
    /// <exception cref="IOException">The last background write failed.</exception>
    public int Save(bool wait = true)
    {
        var error = Interlocked.Exchange(ref _writeError, null);
        var files = new List<(string Path, Func<byte[]> Data, Chunk? Chunk)>();
        foreach (var (key, lazy) in _chunks)
        {
            if (!lazy.IsValueCreated || !lazy.Value.IsCompletedSuccessfully)
                continue;
            var chunk = lazy.Value.Result;
            if (!chunk.Dirty)
                continue;
            var (cx, cz) = UnpackChunkKey(key);
            files.Add((ChunkFile(cx, cz), chunk.Snapshot(), chunk));
            chunk.Dirty = false;
            chunk.SaveStarted();
        }
        var level = LevelBytes();
        files.Add((LevelFile, () => level, null));
        Write(files);
        if (wait)
        {
            FinishWrites();
            error = Interlocked.Exchange(ref _writeError, null) ?? error;
        }
        if (error is not null)
            throw new IOException(error.Message, error);
        return files.Count - 1;
    }

    /// <summary>
    /// Writes a file of this world in the background, after the writes already asked for; with
    /// <paramref name="replaceOnly"/>, only if the file exists. Game thread.
    /// </summary>
    internal void WriteLater(string path, byte[] data, bool replaceOnly = false) => Write([(path, () => data, null)], replaceOnly);

    /// <summary>Waits for the background writes.</summary>
    internal void FinishWrites() => _writes.GetAwaiter().GetResult();

    private void Write(List<(string Path, Func<byte[]> Data, Chunk? Chunk)> files, bool replaceOnly = false)
    {
        var previous = _writes;
        _writes = Task.Run(async () =>
        {
            await previous;
            foreach (var (path, data, chunk) in files)
            {
                try
                {
                    if (!replaceOnly || File.Exists(path))
                        WriteAtomically(path, data());
                }
                catch (Exception e) // whatever it is: the next saves must not stop with this one
                {
                    if (chunk is not null)
                        chunk.Dirty = true; // written again next time
                    _writeError = e;
                }
                chunk?.SaveEnded(); // after Dirty: Unload looks at them in the other order
            }
        });
    }

    /// <summary>Drops clean chunks nobody is near, to bound memory.</summary>
    public void Unload(Func<int, int, bool> keep)
    {
        if (_chunks.Count <= MaxCachedChunks)
            return;
        foreach (var (key, lazy) in _chunks)
        {
            var (cx, cz) = UnpackChunkKey(key);
            if (keep(cx, cz) || !lazy.IsValueCreated || !lazy.Value.IsCompletedSuccessfully || lazy.Value.Result.Saving || lazy.Value.Result.Dirty)
                continue;
            _chunks.TryRemove(key, out _);
        }
        _lastChunk = null; // it may be one of the dropped chunks
    }

    private byte[] LevelBytes() =>
        JsonSerializer.SerializeToUtf8Bytes(new LevelData(Generator.Seed, Time, Spawn.X, Spawn.Y, Spawn.Z, Product.CreatedBy), new JsonSerializerOptions { WriteIndented = true });

    // Write to a temp file then rename, so a crash never leaves a half-written save.
    private static void WriteAtomically(string path, byte[] data)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}

