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

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Bedrokia.Protocol;
using Bedrokia.Protocol.Login;
using Bedrokia.Server.Commands;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom.Entities;
using Bedrokia.Server.Network;
using Bedrokia.Server.Performance;
using Bedrokia.Server.Permissions;
using Bedrokia.Server.Plugins;
using Bedrokia.Transport.NetherNet;
using System.Threading.Channels;

namespace Bedrokia.Server;

/// <summary>
/// Server lifecycle and game loop. All game state (connections, players) is touched from the tick loop only;
/// network and console threads hand work over through <see cref="RunOnMainThread"/>.
/// </summary>
public sealed partial class BedrokiaServer
{
    public const int TicksPerSecond = 20;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly TimeSpan AuthKeysRefresh = TimeSpan.FromMinutes(30);

    private readonly Channel<InboundWorkItem> _mainThread = Channel.CreateUnbounded<InboundWorkItem>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _networkStop = new();

    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AuthKeys _authKeys = new(Http);
    private readonly List<BedrockConnection> _connections = [];
    private readonly List<BedrockConnection> _players = []; // logged in (spawning or in game)
    private long _nextEntityId;
    private NetherNetListener _netherNet = null!;

    /// <summary>Mobs of the overworld (spawning, AI, combat).</summary>
    public MobManager Mobs { get; }

    /// <summary>Boats and minecarts, and players riding them or saddled mobs.</summary>
    public VehicleManager Vehicles { get; }

    /// <summary>Armor stands.</summary>
    public DecorationManager Decorations => field ??= new DecorationManager(this);

    /// <summary>Filled maps: their pixels, drawn from the world.</summary>
    public MapManager Maps { get; }

    /// <summary>Non-player characters spawned by plugins.</summary>
    public NpcManager Npcs { get; }

    /// <summary>Thrown snowballs, eggs, ender pearls and splash potions.</summary>
    public ProjectileManager Projectiles { get; }

    /// <summary>Custom entities defined and spawned by plugins.</summary>
    public CustomEntityManager CustomEntities { get; }

    /// <summary>Packs from resource_packs/, sent to players at login.</summary>
    public ResourcePacks ResourcePacks { get; private set; } = null!;

    /// <summary>Flowing water and lava of the overworld (each world has its own: <see cref="World.Fluids"/>).</summary>
    public Fluids Fluids => World.Fluids;

    /// <summary>Sand and gravel falling as entities in the overworld (see <see cref="World.FallingBlocks"/>).</summary>
    public FallingBlocks FallingBlocks => World.FallingBlocks;

    /// <summary>The Nether: worlds/&lt;level-name&gt;/nether/.</summary>
    public World Nether { get; private set; } = null!;

    // Replaced and never changed: a world may open or close while someone goes through the list.
    private World[] _worlds = [];

    /// <summary>Every open world: the overworld, the Nether, then those of <see cref="LoadWorld"/>.</summary>
    public IEnumerable<World> Worlds => _worlds; // none before RunAsync

    /// <summary>The open world of a dimension (0 overworld, 1 nether).</summary>
    public World WorldOf(int dimension) => dimension == 1 && Nether is not null ? Nether : World;

    // Each world simulates its own items on the ground, liquids and falling blocks.
    private void Attach(World world)
    {
        world.Server = this;
        world.DroppedItems = new DroppedItems(world);
        world.Fluids = new Fluids(this, world);
        world.Redstone = new Redstone(this, world);
        world.FallingBlocks = new FallingBlocks(this, world);
        world.ExperienceOrbs = new ExperienceOrbs(this, world);
        Mobs.Load(world); // its animals appear when their chunks are loaded
        Vehicles.Load(world);
        Decorations.Load(world);
        _worlds = [.. _worlds, world];
    }

    public long NextEntityId() => Interlocked.Increment(ref _nextEntityId);

    public PlayerList Ops { get; } = new("ops.txt");
    public PlayerList Whitelist { get; } = new("white-list.txt");
    public PlayerList Bans { get; } = new("banned-players.txt");
    public PermissionManager Permissions { get; }

    /// <summary>Why <paramref name="name"/> may not join (banned, not whitelisted), or null.</summary>
    internal string? AdmissionRefusal(string name) =>
        Bans.Contains(name) ? "You are banned from this server."
        : Config.Whitelist && !Whitelist.Contains(name) && !Ops.Contains(name) ? "You are not white-listed on this server."
        : null;

    public BedrokiaServer(ServerConfig config, Logger logger, PermissionManager? permissions = null)
    {
        Config = config;
        Logger = logger;
        Permissions = permissions ?? new("permissions.json");
        if (Permissions.LoadError is { } permissionsError)
            logger.Error(permissionsError);
        Commands = new CommandManager(logger); Commands.Server = this;
        Mobs = new MobManager(this);
        Vehicles = new VehicleManager(this);
        Maps = new MapManager(this);
        Npcs = new NpcManager(this);
        Projectiles = new ProjectileManager(this);
        CustomEntities = new CustomEntityManager(this);
        Events = new ServerEvents(logger) { Timings = Timings };
        Scheduler = new ServerScheduler(logger) { Timings = Timings };
        Plugins = new PluginManager(this);
        RegisterBuiltinCommands();
    }

    /// <summary>Folder of the resource packs (relative to the working directory, like PocketMine-MP).</summary>
    public string ResourcePacksDirectory { get; init; } = "resource_packs";

    /// <summary>Folders of the plugin DLLs and of their data (plugin_data/&lt;name&gt;/).</summary>
    public string PluginsDirectory { get; init; } = "plugins";

    public string PluginDataDirectory { get; init; } = "plugin_data";

    public ServerEvents Events { get; }
    public ServerScheduler Scheduler { get; }
    public PluginManager Plugins { get; }

    public static string Version { get; } =
        typeof(BedrokiaServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    public ServerConfig Config { get; }
    public Logger Logger { get; }
    public CommandManager Commands { get; }
    public long CurrentTick { get; internal set; }
    private bool _ticking;
    private int _tickThread;

    /// <summary>True on the game thread while a tick runs (other threads see false: what they send is not buffered).</summary>
    public bool IsTicking => _ticking && (Environment.CurrentManagedThreadId == _tickThread || _tickWorker);

    // A worker of the tick's parallel network steps, each on its own player: it counts as the game thread for that player
    // (sends are buffered, flushes happen). Without it a worker saw IsTicking false: from 4 players nothing was flushed
    // and the movements went out unbatched, ahead of what was queued before.
    [ThreadStatic] private static bool _tickWorker;

    private static void AsTickWorker(Action action)
    {
        _tickWorker = true;
        try { action(); } finally { _tickWorker = false; }
    }

    /// <summary>The overworld; available once <see cref="Started"/> has completed.</summary>
    public World World { get; private set; } = null!;

    internal void InitWorldForTesting(World? world = null)
    {
        LimitRedstone = false; // no player keeps a test's machines awake
        World = world ?? World.OpenOrCreate(Path.Combine(Config.WorldsDirectory, Config.LevelName), Config.Seed);
        _worlds = [];
        ResourcePacks ??= ResourcePacks.Load(ResourcePacksDirectory, Logger);
        World.GetChunkAsync(0, 0).GetAwaiter().GetResult();
        Attach(World);
    }

    /// <summary>Authorization service keys, or null when offline mode is on or they are not fetched yet.</summary>
    public AuthKeys.Snapshot? AuthKeys => Config.OnlineMode ? _authKeys.Current : null;

    /// <summary>Players that finished logging in, including those still loading the world.</summary>
    public IReadOnlyList<BedrockConnection> Players => _players;
    internal List<BedrockConnection> PlayersList => _players;
    /// <summary>Whether redstone-distance and redstone-chunk-limit apply.</summary>
    internal bool LimitRedstone { get; set; } = true;
    internal void AddPlayer(BedrockConnection connection) => _players.Add(connection);

    /// <summary>Server performance and TPS tracker.</summary>
    public PerformanceTracker Performance { get; } = new();

    /// <summary>Subsystem profiling and timings manager (PocketMine-MP / Paper style).</summary>
    public TimingsManager Timings { get; } = new();

    /// <summary>Total number of entities active in the world (mobs, items, falling blocks, players).</summary>
    public int TotalEntitiesCount =>
        Mobs.All.Count + CustomEntities.All.Count + Worlds.Sum(w => (w.DroppedItems?.All.Count ?? 0) + (w.FallingBlocks?.Count ?? 0) + (w.ExperienceOrbs?.All.Count ?? 0)) + _players.Count;

    private long _lastTickTimestamp;

    /// <summary>Completes once the network port is bound (faults if binding fails).</summary>
    public Task Started => _started.Task;

    /// <summary>NetherNet signaling address, available after <see cref="Started"/> when NetherNet is enabled.</summary>
    public IPEndPoint? NetherNetEndPoint => _netherNet?.LocalEndPoint;

    /// <summary>
    /// Like vanilla's "preparing spawn area": the chunks within view-distance of the spawn are loaded (or generated)
    /// before players can join, and stay loaded: the first players do not wait for them nor see holes.
    /// </summary>
    private async Task PrepareSpawnAsync()
    {
        var started = Stopwatch.GetTimestamp();
        var (sx, _, sz) = World.Spawn;
        var chunks = Preload(World, sx >> 4, sz >> 4, Config.ViewDistance);
        await Task.WhenAll(chunks);
        Logger.Info($"Spawn area ready: {chunks.Count} chunks in {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s.");
    }

    /// <summary>Starts loading the chunks within <paramref name="radius"/> of a chunk, nearest first.</summary>
    internal List<Task<Chunk>> Preload(World world, int centerX, int centerZ, int radius)
    {
        var chunks = new List<(int X, int Z, int D)>();
        for (var dx = -radius; dx <= radius; dx++)
        for (var dz = -radius; dz <= radius; dz++)
            if (dx * dx + dz * dz <= radius * radius)
                chunks.Add((centerX + dx, centerZ + dz, dx * dx + dz * dz));
        chunks.Sort((a, b) => a.D.CompareTo(b.D));
        return chunks.ConvertAll(c => world.GetChunkAsync(c.X, c.Z));
    }

    /// <summary>Runs until <see cref="Stop"/> is called.</summary>
    /// <exception cref="System.Net.Sockets.SocketException">The port cannot be bound.</exception>
    public async Task RunAsync()
    {
        Logger.Info($"Starting {Product.Name} {Version} (Bedrock {ProtocolInfo.GameVersion}, protocol {ProtocolInfo.Version})");
        try
        {
            Game.Import.BedrockWorldImport.ImportAll(Config.WorldsDirectory, Logger);
            ResourcePacks = ResourcePacks.Load(ResourcePacksDirectory, Logger);
            World = World.OpenOrCreate(Path.Combine(Config.WorldsDirectory, Config.LevelName), Config.Seed);
            Attach(World);
            var netherFolder = Path.Combine(World.Folder, "nether");
            if (!File.Exists(Path.Combine(netherFolder, "world.properties")))
            {
                Directory.CreateDirectory(netherFolder);
                File.WriteAllText(Path.Combine(netherFolder, "world.properties"), "generator=nether\n");
            }
            Nether = World.OpenOrCreate(netherFolder, World.Generator.Seed);
            Attach(Nether);
            Plugins.LoadAll(PluginsDirectory, PluginDataDirectory);
            Logger.Info($"World '{Config.LevelName}': seed {World.Generator.Seed}, spawn {World.Spawn}.");
            if (Config.Port != 0) // not for the tests' in-memory servers
                await PrepareSpawnAsync();
            _netherNet = new NetherNetListener(new IPEndPoint(IPAddress.Any, Config.Port),
                    ServerIdentityKey.LoadOrCreate(Path.Combine("data", "nethernet-identity.pem")),
                    VerifyNetherNetToken, allowAnonymous: !Config.OnlineMode, Config.ParseWebRtcPorts(),
                    sharedUdpPort: Config.SharesWebRtcPort ? Config.Port : null)
            {
                // Pterodactyl gives 0.0.0.0 for an allocation on every address: not one players can reach.
                PublicAddress = IPAddress.TryParse(Config.PublicIp, out var publicIp) && !publicIp.Equals(IPAddress.Any) ? publicIp : DetectPublicIp(),
            };
        }
        catch (Exception e)
        {
            _started.TrySetException(e);
            throw;
        }

        _netherNet.SessionOpened += OnNetherNetSessionOpened;
        _netherNet.Trace += message => Logger.Debug(message);
        using (_netherNet)
        {
            var signaling = _netherNet.RunAsync(_networkStop.Token);
            var auth = Config.OnlineMode ? RefreshAuthKeysAsync(_stop.Token) : Task.CompletedTask;
            // Port 0 is the tests' in-memory server: no network calls there.
            var updates = Config.CheckUpdates && Config.Port != 0 ? UpdateChecker.RunAsync(Version, Logger, _stop.Token) : Task.CompletedTask;
            if (!Config.OnlineMode)
                Logger.Warn("OnlineMode is off: player identities are NOT verified. Anyone can join under any name.");
            var (firstUdp, lastUdp) = Config.WebRtcPortRange();
            Logger.Info(_netherNet.SharedUdpPort is { } udp
                ? $"Listening on port {_netherNet.LocalEndPoint.Port}: TCP (join) + UDP {udp} (every player). Type 'help' for commands."
                : $"Listening on port {_netherNet.LocalEndPoint.Port}: TCP (join) + UDP {firstUdp}-{lastUdp} (players). Type 'help' for commands.");
            _started.TrySetResult();
            if (Events.HasServerStarted) Events.OnServerStarted(new ServerStartedEvent(this));

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / TicksPerSecond));
            try
            {
                while (true)
                {
                    var nextTick = timer.WaitForNextTickAsync(_stop.Token).AsTask();
                    while (!nextTick.IsCompleted)
                    {
                        var packets = _mainThread.Reader.WaitToReadAsync(_stop.Token).AsTask();
                        if (await Task.WhenAny(nextTick, packets) != packets || !await packets)
                            break;
                        try
                        {
                            HandleBetweenTicks();
                        }
                        catch (Exception ex)
                        {
                            Logger.Error($"Unhandled error between ticks: {ex}");
                        }
                    }
                    if (!await nextTick)
                        break;
                    try
                    {
                        Tick();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Unhandled tick error: {ex}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }

            if (Events.HasServerStop) Events.OnServerStop(new ServerStopEvent(this));
            foreach (var connection in _connections.ToList())
            {
                connection.Disconnect("Server closed.", DisconnectReason.Shutdown);
                OnConnectionClosed(connection, "Server closed."); // saved and PlayerQuit now: the closes arrive after the last tick
            }
            Plugins.DisableAll();
            SaveWorld(wait: true);
            await Task.Delay(600); // let NetherNet sessions flush their Disconnect packet
            _networkStop.Cancel();
            await signaling;
            await auth;
            await updates;
        }
        Logger.Info("Server stopped.");
    }

    /// <summary>Requests a clean shutdown. Safe to call from any thread, more than once.</summary>
    public void Stop()
    {
        if (!_stop.IsCancellationRequested)
            Logger.Info("Stopping server...");
        _stop.Cancel();
    }

    /// <summary>Runs <paramref name="action"/> on the game thread during the next tick. Safe to call from any thread.</summary>
    public void RunOnMainThread(Action action) => _mainThread.Writer.TryWrite(new InboundWorkItem(null, null, 0, action));

    internal void EnqueueInboundPacket(BedrockConnection connection, byte[] pooledPacket, int length) =>
        _mainThread.Writer.TryWrite(new InboundWorkItem(connection, pooledPacket, length, null));

    /// <summary>Queues a console line; it runs on the next tick. Safe to call from any thread.</summary>
    public void EnqueueCommand(string line) => RunOnMainThread(() => Commands.Dispatch(line));

    /// <summary>Dispatches a pre-encoded batch directly to target connections without redundant re-encoding.</summary>
    public void BroadcastPreEncoded(byte[] framedData, IEnumerable<BedrockConnection> targets, bool preferUnreliable = false)
    {
        foreach (var player in targets)
            player.SendRawBatch(framedData, preferUnreliable);
    }

    /// <summary>Sends <paramref name="packet"/> to every player in game and logs <paramref name="log"/>.</summary>
    public void Broadcast(byte[] packet, string log)
    {
        Logger.Info(log);
        Broadcast(packet);
    }

    public void BroadcastMessage(string message) => Broadcast(Packets.Text(TextType.Raw, message), StripFormatting(message));

    public void BroadcastTip(string text) => Broadcast(Packets.Text(TextType.Tip, text));

    public void BroadcastPopup(string text) => Broadcast(Packets.Text(TextType.Popup, text));

    public void BroadcastActionBar(string text) => ForEachInGame(p => p.SendActionBar(text));

    public void BroadcastTitle(string title, string subtitle = "", int fadeIn = 10, int stay = 60, int fadeOut = 20) =>
        ForEachInGame(p => p.SendTitle(title, subtitle, fadeIn, stay, fadeOut));

    private void ForEachInGame(Action<BedrockConnection> action)
    {
        foreach (var player in _players)
            if (player.IsInGame)
                action(player);
    }

    // Broadcasts go into each player's batch of the tick (one compressed message per player per tick). Encoding a
    // packet once and sending it on its own to everyone flushed each player's batch and multiplied the messages.

    /// <summary>Sends <paramref name="packet"/> to every player in game.</summary>
    public void Broadcast(byte[] packet)
    {
        foreach (var player in _players)
            if (player.IsInGame)
                player.Send(packet);
    }

    public void BroadcastExcept(BedrockConnection except, byte[] packet)
    {
        foreach (var player in _players)
            if (player.IsInGame && player != except)
                player.Send(packet);
    }

    /// <summary>Sends <paramref name="packet"/> to the players in <paramref name="world"/> only (blocks, entities, effects).</summary>
    public void BroadcastIn(World world, byte[] packet)
    {
        foreach (var player in _players)
            if (player.IsInGame && player.World == world)
                player.Send(packet);
    }

    public void BroadcastInExcept(World world, BedrockConnection except, byte[] packet)
    {
        foreach (var player in _players)
            if (player.IsInGame && player != except && player.World == world)
                player.Send(packet);
    }

    /// <summary>Sends <paramref name="packet"/> to viewers of chunk (chunkX, chunkZ), or world-wide if chunk not cached.</summary>
    public void BroadcastInChunk(World world, int chunkX, int chunkZ, byte[] packet)
    {
        if (world.LoadedChunk(chunkX, chunkZ) is not { } chunk)
        {
            BroadcastIn(world, packet);
            return;
        }
        foreach (var viewer in chunk.Viewers)
            if (viewer.IsInGame)
                viewer.Send(packet);
    }


    /// <summary>Like <see cref="BroadcastInChunk"/>, without <paramref name="except"/>.</summary>
    public void BroadcastInChunkExcept(World world, int chunkX, int chunkZ, BedrockConnection except, byte[] packet)
    {
        if (world?.LoadedChunk(chunkX, chunkZ) is not { } chunk)
        {
            BroadcastInExcept(world!, except, packet);
            return;
        }
        foreach (var viewer in chunk.Viewers)
            if (viewer.IsInGame && viewer != except)
                viewer.Send(packet);
    }

    // "§e" colour codes are for the game, not for the console.
    private static string StripFormatting(string text) => System.Text.RegularExpressions.Regex.Replace(text, "§.", "");

    private void SavePlayer(BedrockConnection player, bool leaving = false)
    {
        // Items left in the crafting grid or on the cursor go back to the inventory (dropped if full).
        if (leaving)
            foreach (var stack in player.Inventory.ReturnCraftingItems())
                DropItem(stack, player.Position.X, player.Position.Y - BedrockConnection.EyeHeight + 0.5f, player.Position.Z, world: player.World);
        try
        {
            player.Snapshot().Write(player.Info!.Uuid);
        }
        catch (IOException e)
        {
            Logger.Error($"Could not save {player.Name}: {e.Message}");
        }
    }

    // A player who left was saved alone: the chests and what the plugins keep follow, or a crash would lose or double items.
    private bool _saveSoon;

    private void SaveWorld(bool wait = false)
    {
        _saveSoon = false;
        foreach (var world in Worlds)
        {
            if (Events.HasWorldSave) Events.OnWorldSave(new WorldSaveEvent(world)); // plugins save at the same tick as the chests and the players
            try
            {
                Mobs.Save(world); // before the chunks: their save waits for the writes when asked to
                Vehicles.Save(world);
                Decorations.Save(world);
                if (world.Save(wait) is > 0 and var saved)
                    Logger.Debug($"Saved {saved} chunk(s).");
            }
            catch (IOException e)
            {
                Logger.Error($"Could not save the world: {e.Message}");
            }
        }
        try
        {
            Maps.Save();
            foreach (var player in _players.Where(p => p.IsInGame))
                player.Snapshot().Write(player.Info!.Uuid);
        }
        catch (IOException e)
        {
            Logger.Error($"Could not save the maps and players: {e.Message}");
        }
    }

    /// <summary>
    /// Gravity blocks (sand, red sand, gravel, concrete powder) from (x, y, z) upwards fall onto the first
    /// supporting block below. Call after a block changes at or under (x, y, z). Default world: the overworld.
    /// </summary>
    public void ApplyGravity(int x, int y, int z, World? world = null)
    {
        world ??= World;
        for (var cy = y; cy < Chunk.MaxY; cy++)
        {
            var block = world.GetBlock(x, cy, z);
            if (block is null || !Falls(block))
                return;
            if (BlockPhysics.IsSolid(world.GetBlock(x, cy - 1, z)) || cy <= Chunk.MinY)
                return; // supported: nothing above it can fall either
            world.SetBlock(x, cy, z, Blocks.Air);
            BroadcastIn(world, Packets.UpdateBlock(x, cy, z, Blocks.Air.NetworkId));
            world.FallingBlocks.Spawn(x, cy, z, block); // the blocks above follow in the next loop turns
        }
    }

    private static bool Falls(BlockType block) =>
        block.Name is "minecraft:sand" or "minecraft:red_sand" or "minecraft:gravel" || block.Name.EndsWith("_concrete_powder")
        || Anvil.IsAnvilBlock(block.Name) || block.Name is "minecraft:dragon_egg" or "minecraft:suspicious_sand" or "minecraft:suspicious_gravel" or "minecraft:snow_layer";

    /// <summary>Removes every item lying on the ground in every world (a "clear lag"); returns how many there were.</summary>
    public int ClearDroppedItems()
    {
        var count = 0;
        foreach (var world in Worlds)
            foreach (var item in world.DroppedItems?.All.ToList() ?? [])
            {
                world.DroppedItems!.Remove(item);
                BroadcastIn(world, Packets.RemoveActor(item.EntityId));
                count++;
            }
        return count;
    }

    /// <summary>Drops <paramref name="stack"/> at the given position (it falls to the ground). Default world: the overworld.</summary>
    public void DropItem(ItemStack stack, float x, float y, float z, (float X, float Y, float Z)? velocity = null,
        int pickupDelay = DroppedItems.PickupDelayTicks, World? world = null)
    {
        world ??= World;
        if (world?.DroppedItems is null)
            return;
        var item = world.DroppedItems.Spawn(Interlocked.Increment(ref _nextEntityId), stack, x, y, z, CurrentTick);
        if (velocity is { } v)
            (item.Vx, item.Vy, item.Vz) = v;
        item.PickupDelay = pickupDelay;
        item.SentPosition = (item.X, item.Y, item.Z);
        item.SentVelocity = (item.Vx, item.Vy, item.Vz);
        BroadcastIn(world, InventoryPackets.AddItemActor(item.EntityId, stack, item.X, item.Y + DroppedItems.NetworkOffset, item.Z, item.Vx, item.Vy, item.Vz));
    }

    /// <summary>Drops experience orbs worth <paramref name="points"/>, which fly to the players close by. Default world: the overworld.</summary>
    public void DropExperience(int points, double x, double y, double z, World? world = null) => (world ?? World)?.ExperienceOrbs?.Drop(points, x, y, z);

    /// <summary>Players see items shown with <see cref="ShowItem"/> within this many blocks.</summary>
    public const float ShownItemRange = 10;

    /// <summary>
    /// Shows <paramref name="stack"/> floating still at a position in <paramref name="world"/> (default: the overworld),
    /// as a crystal chest shows what it holds, to the players within <see cref="ShownItemRange"/> blocks. Nobody can pick
    /// it up. Returns its id, for <see cref="HideItem"/>.
    /// </summary>
    public long ShowItem(ItemStack stack, float x, float y, float z, World? world = null)
    {
        world ??= World;
        var id = NextEntityId();
        world.ShownItems[id] = (stack, x, y, z); // sent by TickShownItems to whoever is near
        Logger.Debug($"Shown item #{id}: {stack.Type.Name} x{stack.Count} at ({x:0.##}, {y:0.##}, {z:0.##}).");
        return id;
    }

    /// <summary>Removes an item shown with <see cref="ShowItem"/>.</summary>
    public void HideItem(long id, World? world = null)
    {
        world ??= World;
        if (!world.ShownItems.Remove(id))
            return;
        Logger.Debug($"Hidden item #{id}.");
        foreach (var player in _players)
            if (player.SeenShownItems.Remove(id))
                player.Send(Packets.RemoveActor(id));
    }

    // Every half second: each player gets the shown items that came within range and loses those now too far.
    private void TickShownItems()
    {
        if (CurrentTick % 10 != 0)
            return;
        const float range2 = ShownItemRange * ShownItemRange;
        foreach (var player in _players)
        {
            if (!player.IsInGame)
                continue;
            var shownItems = player.World.ShownItems;
            if (shownItems.Count == 0 && player.SeenShownItems.Count == 0)
                continue;
            var (px, py, pz) = player.Position;
            static float Dist2(float px, float py, float pz, (ItemStack, float X, float Y, float Z) s) =>
                (s.X - px) * (s.X - px) + (s.Y - py) * (s.Y - py) + (s.Z - pz) * (s.Z - pz);
            foreach (var id in player.SeenShownItems.ToList())
                if (!shownItems.TryGetValue(id, out var seen) || Dist2(px, py, pz, seen) > range2)
                {
                    player.SeenShownItems.Remove(id);
                    player.Send(Packets.RemoveActor(id));
                }
            foreach (var (id, shown) in shownItems)
                if (Dist2(px, py, pz, shown) <= range2 && player.SeenShownItems.Add(id))
                    player.Send(InventoryPackets.AddItemActor(id, shown.Stack, shown.X, shown.Y, shown.Z, 0, 0, 0, still: true));
        }
    }

    internal void TickDroppedItems(World world)
    {
        var items = world.DroppedItems;
        if (items is null)
            return;
        items.Tick();
        // Moving items: their position every other tick to the players who see their chunk (the client simulates
        // them in between); at rest: once, with a zero motion. A motion every tick made them jitter.
        var everyOther = CurrentTick % 2 == 0;
        foreach (var item in items.All)
        {
            var resting = item.OnGround && item.Vx == 0 && item.Vz == 0;
            var (sx, sy, sz) = item.SentPosition;
            var moved = float.IsNaN(sx) || MathF.Abs(item.X - sx) + MathF.Abs(item.Y - sy) + MathF.Abs(item.Z - sz) > 0.001f;
            if (!moved || !resting && !everyOther)
                continue;
            item.SentPosition = (item.X, item.Y, item.Z);
            int cx = (int)MathF.Floor(item.X) >> 4, cz = (int)MathF.Floor(item.Z) >> 4;
            BroadcastInChunk(world, cx, cz, EntityPackets.MoveAbsolute(item.EntityId, item.X, item.Y + DroppedItems.NetworkOffset, item.Z, 0, 0, item.OnGround));
            if (resting && item.SentVelocity != (0, 0, 0))
            {
                item.SentVelocity = (0, 0, 0);
                BroadcastInChunk(world, cx, cz, EntityPackets.Motion(item.EntityId, 0, 0, 0));
            }
        }

        DestroyItemsOnCactus(world);
        if (CurrentTick % 20 == 0)
        {
            foreach (var item in items.Expire(CurrentTick))
                BroadcastIn(world, Packets.RemoveActor(item.EntityId));
            foreach (var item in items.Merge(CurrentTick))
                BroadcastIn(world, Packets.RemoveActor(item.EntityId));
        }

        if (items.All.Count == 0)
            return;
        foreach (var player in _players)
        {
            if (!player.IsInGame || player.World != world || player.Dead)
                continue;
            var (pcx, pcz) = player.ChunkPosition;
            for (var dx = -1; dx <= 1; dx++)
            for (var dz = -1; dz <= 1; dz++)
            {
                if (items.InChunk(pcx + dx, pcz + dz) is not { Count: > 0 } candidateItems)
                    continue;
                // Backwards: a picked up item leaves this list.
                for (var i = candidateItems.Count - 1; i >= 0; i--)
                {
                    if (i >= candidateItems.Count)
                        continue;
                    var item = candidateItems[i];
                    if (CurrentTick - item.SpawnTick < item.PickupDelay)
                        continue; // just dropped: not yet (the player who threw it would take it back at once)
                    // Dragonfly checkNearby sideways (item box grown by 1 touches the player's); up to 2 blocks above or below the feet.
                    var feet = player.Position.Y - BedrockConnection.EyeHeight;
                    if (Math.Abs(player.Position.X - item.X) >= 1.425 || Math.Abs(player.Position.Z - item.Z) >= 1.425
                        || Math.Abs(feet - item.Y) >= 2)
                        continue;
                    var stack = item.Stack;
                    if (Events.HasPlayerPickupItem)
                    {
                        var ev = new PlayerPickupItemEvent(player, item);
                        if (!Events.OnPlayerPickupItem(ev))
                            continue;
                        stack = ev.Item; // a plugin may change what is picked up
                    }
                    var (packets, remaining) = player.Inventory.Add(stack);
                    if (remaining == stack.Count)
                        continue; // inventory full
                    player.Send([.. packets]);
                    items.Remove(item);
                    BroadcastIn(world, InventoryPackets.TakeItemActor(item.EntityId, player.EntityId));
                    BroadcastIn(world, Packets.RemoveActor(item.EntityId));
                    if (remaining > 0)
                        DropItem(stack.Split(remaining), item.X, item.Y, item.Z, world: world); // ponytail: leftover respawns as a new entity
                }
            }
        }
    }


    internal void Tick()
    {
        var tickStart = Stopwatch.GetTimestamp();
        double intervalMs = _lastTickTimestamp > 0 ? Stopwatch.GetElapsedTime(_lastTickTimestamp, tickStart).TotalMilliseconds : 50.0;
        _lastTickTimestamp = tickStart;
        var wasTicking = _ticking;
        _ticking = true;
        _tickThread = Environment.CurrentManagedThreadId;

        try
        {
            using (Timings.Track(Timings.FullTick))
            {
                CurrentTick++;
                foreach (var world in _worlds)
                    if (world != Nether && world.Settings.DaylightCycle)
                        world.Time++;

                using (Timings.Track(Timings.DroppedItems))
                {
                    foreach (var world in Worlds)
                    {
                        TickDroppedItems(world);
                        world.ExperienceOrbs?.Tick();
                    }
                    TickShownItems();
                }

                using (Timings.Track(Timings.Mobs))
                {
                    Mobs.Tick(CurrentTick);
                    Vehicles.Tick(CurrentTick);
                    Decorations.Tick(CurrentTick);
                    Maps.Tick(CurrentTick);
                    Npcs.Tick(CurrentTick);
                    CustomEntities.Tick(CurrentTick);
                    Projectiles.Tick();
                    TickFireworks();
                }

                using (Timings.Track(Timings.FallingBlocks))
                    foreach (var world in Worlds)
                        world.FallingBlocks.Tick();

                using (Timings.Track(Timings.Furnaces))
                {
                    TickFurnaces();
                    TickHoppers();
                    TickMachines();
                    TickSpawners();
                    foreach (var player in _players.Where(p => p.IsInGame))
                        player.SyncBundles();
                }

                using (Timings.Track(Timings.Blocks))
                    TickBlocks();

                using (Timings.Track(Timings.Events))
                {
                    Scheduler.Tick(CurrentTick);
                    Events.OnTick(CurrentTick);
                }

                using (Timings.Track(Timings.Players))
                {
                    foreach (var player in _players.Where(p => p.IsInGame))
                        player.TickHealth();
                }

                if (World is not null && CurrentTick % (TicksPerSecond * 30) == 0)
                    BroadcastTime();

                if (World is not null && (CurrentTick % (TicksPerSecond * Config.AutosaveInterval) == 0 || _saveSoon && CurrentTick % TicksPerSecond == 0))
                {
                    using (Timings.Track(Timings.World))
                    {
                        SaveWorld();
                        var (spawnX, spawnZ) = (World.Spawn.X >> 4, World.Spawn.Z >> 4);
                        foreach (var world in Worlds)
                            world.Unload((x, z) => world == World && Math.Abs(x - spawnX) <= Config.ViewDistance
                                                                   && Math.Abs(z - spawnZ) <= Config.ViewDistance // the spawn stays ready
                                                  || _players.Any(p =>
                        {
                            if (p.World != world)
                                return false;
                            var (px, pz) = p.ChunkPosition;
                            var r = p.ViewRadius + 2;
                            return Math.Abs(px - x) <= r && Math.Abs(pz - z) <= r;
                        }));
                    }
                }

                using (Timings.Track(Timings.MainThread))
                    DrainMainThread();

                FlushAllConnections();
            }
        }
        finally
        {
            _ticking = wasTicking;
        }

        Timings.OnTickEnd();
        var elapsedMs = Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds;
        Performance.OnTick(elapsedMs, intervalMs);
    }

    /// <summary>
    /// Packets that arrive between two ticks are handled at once and their answers sent, instead of waiting up to
    /// 50 ms for the next tick: a hit shows its damage and knockback right away (PvP). Movement stays per tick.
    /// </summary>
    internal void HandleBetweenTicks()
    {
        var wasTicking = _ticking;
        _ticking = true;
        _tickThread = Environment.CurrentManagedThreadId;
        try
        {
            DrainMainThread();
            FlushOutgoingAll();
        }
        finally
        {
            _ticking = wasTicking;
        }
    }

    private void DrainMainThread()
    {
        var reader = _mainThread.Reader;
        while (reader.TryRead(out var item))
        {
            if (item.ControlAction is { } action)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Logger.Error($"Unhandled error in tick {CurrentTick}: {e}");
                }
            }
            else if (item.Connection is { } conn && item.PooledPacket is { } pooled)
            {
                try
                {
                    conn.HandlePacket(pooled, item.Length);
                }
                catch (Exception e)
                {
                    Logger.Error($"Packet handling error in tick {CurrentTick}: {e}");
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(pooled);
                }
            }
        }
    }

    // Movement first (game logic, this thread), then each player's packets compressed, encrypted and sent: every
    // connection has its own codec and transport, so with several players this runs on all the cores at once.
    private void FlushAllConnections()
    {
        using (Timings.Track(Timings.Movement))
        {
            // 1. Game thread: each movement applied (events, chunks), its packet filed under its chunk.
            _movesByChunk.Clear();
            _playersByChunk = null;
            for (var i = 0; i < _connections.Count; i++)
                _connections[i].SendQueuedChunks();
            for (var i = 0; i < _connections.Count; i++)
            {
                var conn = _connections[i];
                if (conn.FlushTickMovement() is not { } packet)
                    continue;
                var key = (conn.World, World.ChunkKey(conn.ChunkPosition.X, conn.ChunkPosition.Z));
                if (!_movesByChunk.TryGetValue(key, out var moves))
                    _movesByChunk[key] = moves = [];
                moves.Add((conn, packet));
            }
            // 2. All cores: every player takes the movements of the chunks it sees. A worker only writes to the
            // queue of its own player and only reads the rest: no locks, nothing shared changes.
            if (_movesByChunk.Count > 0)
            using (Timings.Track(Timings.MovementDelivery))
            {
                if (_connections.Count < ParallelFlushPlayers)
                    for (var i = 0; i < _connections.Count; i++)
                        DeliverMoves(_connections[i]);
                else
                    Parallel.For(0, _connections.Count, i => AsTickWorker(() => DeliverMoves(_connections[i])));
            }
        }
        using (Timings.Track(Timings.Network))
            FlushOutgoingAll();
    }

    private readonly Dictionary<(World, long), List<(BedrockConnection Mover, byte[] Packet)>> _movesByChunk = [];

    private ILookup<(World, int, int), BedrockConnection>? _playersByChunk;

    /// <summary>
    /// Players standing in a chunk when this tick's chunks are sent. Sorted once a tick, and only if a chunk is sent:
    /// walking every player for every chunk of every player is slow when many join.
    /// </summary>
    internal IEnumerable<BedrockConnection> PlayersStandingIn(World world, int chunkX, int chunkZ) =>
        (_playersByChunk ??= _players.ToLookup(p => (p.World, p.ChunkPosition.X, p.ChunkPosition.Z)))[(world, chunkX, chunkZ)];

    private void DeliverMoves(BedrockConnection viewer)
    {
        if (!viewer.IsInGame)
            return;
        var world = viewer.World;
        foreach (var chunk in viewer.SentChunks)
        {
            if (!_movesByChunk.TryGetValue((world, chunk), out var moves))
                continue;
            foreach (var (mover, packet) in moves)
                if (mover != viewer)
                    viewer.Send(packet);
        }
    }

    private void FlushOutgoingAll()
    {
        if (_connections.Count < ParallelFlushPlayers)
        {
            for (var i = 0; i < _connections.Count; i++)
                _connections[i].FlushOutgoing();
            return;
        }
        Parallel.For(0, _connections.Count, i => AsTickWorker(_connections[i].FlushOutgoing));
    }

    private const int ParallelFlushPlayers = 4; // below, starting the workers costs more than it saves

    // Network thread: subscribe right away (no packet may be missed), then hand everything to the game thread.
    // Signaling thread.
    private void OnNetherNetSessionOpened(NetherNetSession session)
    {
        var connection = new BedrockConnection(this, new NetherNetTransport(session), Interlocked.Increment(ref _nextEntityId));
        RunOnMainThread(() => _connections.Add(connection));
        session.Connected += s => Logger.Debug($"{s.RemoteEndPoint} connected (NetherNet).");
        session.PacketReceived += (_, batch) =>
        {
            try
            {
                connection.OnBatchReceived(batch);
            }
            catch (Exception e)
            {
                Logger.Warn($"Packet batch decode error: {e.Message}");
            }
        };
        session.Closed += (_, reason) => RunOnMainThread(() => OnConnectionClosed(connection, reason));
    }

    // Signaling thread. Online: token signed by the authorization service; offline: unverified.
    /// <summary>
    /// In Docker (Pterodactyl) without public-ip, the container's 172.x address would be sent to players and WebRTC
    /// fails: ask a STUN server for the public address instead. Outside Docker the local addresses work.
    /// </summary>
    private IPAddress? DetectPublicIp()
    {
        if (!File.Exists("/.dockerenv") && Environment.GetEnvironmentVariable("P_SERVER_UUID") is null)
            return null;
        try
        {
            if (SIPSorcery.Net.STUNClient.GetPublicIPAddress("stun.l.google.com", 19302) is { } ip)
            {
                Logger.Info($"public-ip is empty: players will connect to {ip} (found with STUN). Set public-ip in server.properties to choose it.");
                return ip;
            }
        }
        catch (Exception e)
        {
            Logger.Debug($"STUN failed: {e.Message}");
        }
        Logger.Warn("public-ip is empty and the public address could not be found: set public-ip in server.properties, or players will get \"WebRTC connection failed\".");
        return null;
    }

    private ECDsa VerifyNetherNetToken(string token)
    {
        var keys = AuthKeys;
        if (Config.OnlineMode && keys is null)
            throw new LoginException("The server cannot reach Xbox Live right now. Try again in a minute.");
        return LoginRequest.VerifyMultiplayerToken(token, keys, DateTimeOffset.UtcNow).ClientKey;
    }

    private void OnConnectionClosed(BedrockConnection connection, string reason)
    {
        if (!_connections.Remove(connection))
            return;
        var wasInGame = connection.IsInGame; // read before OnClosed() changes the stage
        connection.OnClosed();
        Vehicles.Dismount(connection, teleport: false);
        Mobs.Forget(connection);
        Vehicles.Forget(connection);
        Decorations.Forget(connection);
        Npcs.Forget(connection);
        CustomEntities.Forget(connection);
        _players.Remove(connection);
        if (wasInGame)
        {
            connection.CloseContainer(notifyClient: false); // a plugin menu gets its OnClose
            SavePlayer(connection, leaving: true);
            _saveSoon = true;
            Broadcast(Packets.RemoveActor(connection.EntityId));
            Broadcast(PlayerPackets.PlayerListRemove(connection.Info!.Uuid));
            var quitEv = new PlayerQuitEvent(connection, $"§e{connection.Name} left the game");
            Events.OnQuit(quitEv);
            if (!string.IsNullOrEmpty(quitEv.BroadcastMessage))
                BroadcastMessage(quitEv.BroadcastMessage);
        }
        Logger.Info($"{connection.Name} disconnected: {reason}.");
    }

    /// <summary>Called after a successful login. Kicks an older session of the same account.</summary>
    internal bool TryReserveSlot(BedrockConnection connection)
    {
        var identity = connection.Identity!;
        var existing = _players.FirstOrDefault(p =>
            (identity.Xuid.Length > 0 && p.Identity!.Xuid == identity.Xuid)
            || string.Equals(p.Identity!.Name, identity.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // Save and freeze the old session now: the new one loads this save, and the old one must not
            // act or save again afterwards (that would duplicate or roll back items).
            if (existing.IsInGame)
            {
                SavePlayer(existing, leaving: true);
                _saveSoon = true;
                Broadcast(Packets.RemoveActor(existing.EntityId));
                Broadcast(PlayerPackets.PlayerListRemove(existing.Info!.Uuid));
            }
            existing.Disconnect("Logged in from another location.");
            existing.OnClosed();
            _players.Remove(existing);
        }
        if (_players.Count >= Config.MaxPlayers)
            return false;
        _players.Add(connection);
        return true;
    }

    // The newcomer gets everyone (itself included) in its player list and sees the others; they see it.
    internal void OnPlayerJoined(BedrockConnection connection)
    {
        var others = _players.Where(p => p.IsInGame && p != connection).ToList();
        connection.Send(PlayerPackets.PlayerListAdd([.. others.Select(p => p.Info!), connection.Info!]));
        foreach (var other in others.Where(o => o.World == connection.World && !o.Vanished))
            connection.Send(other.AddPlayerPacket());

        var info = connection.Info!;
        BroadcastExcept(connection, PlayerPackets.PlayerListAdd([info]));
        BroadcastInExcept(connection.World, connection, connection.AddPlayerPacket());
        foreach (var item in connection.World.DroppedItems.All)
            connection.Send(InventoryPackets.AddItemActor(item.EntityId, item.Stack, item.X, item.Y, item.Z, item.Vx, item.Vy, item.Vz));
        foreach (var orb in connection.World.ExperienceOrbs.All)
            connection.Send(ExperienceOrbs.Packet(orb));
        foreach (var customEntity in CustomEntities.InWorld(connection.World))
            customEntity.SendTo(connection);
        var joinEv = new PlayerJoinEvent(connection, $"§e{connection.Name} joined the game");
        Events.OnJoin(joinEv);
        if (!string.IsNullOrEmpty(joinEv.BroadcastMessage))
            BroadcastMessage(joinEv.BroadcastMessage);
    }

    private async Task RefreshAuthKeysAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = AuthKeysRefresh;
            try
            {
                var first = _authKeys.Current is null;
                await _authKeys.RefreshAsync(cancellationToken);
                if (first)
                    Logger.Info("Xbox Live authentication keys loaded.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or TaskCanceledException)
            {
                Logger.Warn($"Cannot load Xbox Live authentication keys ({e.Message}); retrying in 30 s. Players cannot log in until then.");
                delay = TimeSpan.FromSeconds(30);
            }
            try
            {
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // Bedrock server-list format; field order is fixed by the client.
    private static bool TryParseGameMode(string value, out GameMode mode)
    {
        mode = value.ToLowerInvariant() switch
        {
            "0" or "s" or "survival" => GameMode.Survival,
            "1" or "c" or "creative" => GameMode.Creative,
            "2" or "a" or "adventure" => GameMode.Adventure,
            "3" or "6" or "sp" or "spectator" => GameMode.Spectator,
            _ => (GameMode)(-1),
        };
        return Enum.IsDefined(mode);
    }

    private BedrockConnection? FindPlayer(string name) =>
        _players.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    // Target players: a name, @a (everyone), @s / @p / @r (the sender in game).
    private List<BedrockConnection> Targets(CommandSender sender, string selector)
    {
        var targets = selector switch
        {
            "@a" or "@e" => _players.Where(p => p.IsInGame).ToList(),
            "@s" or "@p" or "@r" => sender.Player is { } self ? [self] : [],
            _ => FindPlayer(selector) is { } player ? [player] : [],
        };
        if (targets.Count == 0)
            sender.Reply($"§cNo player matches '{selector}'.");
        return targets;
    }

    // The console must name a player.
    private static BedrockConnection Self(CommandSender sender) => sender.Player ?? throw new CommandUsageException();

    private static int Int(string value, int min, int max) =>
        int.TryParse(value, out var n) && n >= min && n <= max ? n : throw new CommandUsageException();

    // "~" and "~5" are relative to the current coordinate.
    private static float Coordinate(string value, float current)
    {
        var relative = value.StartsWith('~');
        var text = relative ? value[1..] : value;
        if (text.Length == 0 && relative)
            return current;
        if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
            throw new CommandUsageException();
        return relative ? current + number : number;
    }

    private static void Teleport(CommandSender sender, List<BedrockConnection> who, BedrockConnection destination)
    {
        var (x, y, z) = destination.Position;
        foreach (var target in who)
        {
            target.Teleport(x, y - BedrockConnection.EyeHeight, z);
            sender.Reply($"Teleported {target.Name} to {destination.Name}.");
        }
    }

    // @s, @p, @r, @a, @e for every command (players only; selector arguments in brackets are ignored).
    private IReadOnlyList<string>? ResolveSelector(CommandSender sender, string word)
    {
        if (word.Length < 2 || word[0] != '@' || word.Length > 2 && word[2] != '[')
            return null;
        var players = _players.Where(p => p.IsInGame).ToList();
        var self = sender.Player;
        switch (word[1])
        {
            case 's':
                return self is null ? [] : [self.Name];
            case 'p':
                var candidates = self is null ? players : players.Where(p => p.World == self.World).ToList();
                var nearest = self is null ? candidates.FirstOrDefault() : candidates.MinBy(p =>
                    Math.Pow(p.Position.X - self.Position.X, 2) + Math.Pow(p.Position.Y - self.Position.Y, 2) + Math.Pow(p.Position.Z - self.Position.Z, 2));
                return nearest is null ? [] : [nearest.Name];
            case 'r':
                return players.Count == 0 ? [] : [players[Random.Shared.Next(players.Count)].Name];
            case 'a' or 'e':
                return [.. players.Select(p => p.Name)];
            default:
                return null;
        }
    }

    private void RegisterBuiltinCommands()
    {
        Commands.SelectorResolver = ResolveSelector;
        void Add(string name, string description, string usage, string permission, Action<CommandSender, string[]> run) =>
            Commands.Register(name, description, usage, permission, run);
        void Alias(string alias, string target, string usage, string permission) =>
            Commands.Register(alias, $"Alias of {target}.", usage, permission, (sender, args) => Commands.Dispatch(sender, target + " " + string.Join(' ', args)));

        Add("help", "Lists the available commands.", "", "bedrokia.command.help", (sender, _) =>
        {
            foreach (var command in Commands.All.Where(c => sender.HasPermission(c.Permission)))
                sender.Reply($"§6/{command.Name} {CommandManager.DisplayUsage(command.Usage)}§r - {command.Description}");
        });
        Add("version", "Shows the server and Bedrock versions.", "", "bedrokia.command.version", (sender, _) =>
            sender.Reply($"{Product.Name} {Version} - Bedrock {ProtocolInfo.GameVersion} (protocol {ProtocolInfo.Version})"));
        Add("plugin", "Lists the plugins, or shows one.", "[name]", "bedrokia.command.plugin", (sender, args) =>
        {
            if (args.Length > 0)
            {
                if (Plugins.Loaded.FirstOrDefault(l => l.Plugin.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase)) is not { } found)
                {
                    sender.Reply($"§cNo plugin named '{args[0]}'. Type plugin for the list.");
                    return;
                }
                var info = found.Plugin.Info;
                sender.Reply($"§a{info.Name}§r v{info.Version}" + (info.Author.Length > 0 ? $" by {info.Author}" : "") + $" - {found.Plugin.Description}");
                if (info.Commands.Count > 0)
                    sender.Reply($"§7Commands: {string.Join(", ", info.Commands.Keys.Select(c => "/" + c))}");
                if (info.Depend.Count > 0)
                    sender.Reply($"§7Depends on: {string.Join(", ", info.Depend)}");
                sender.Reply($"§7Loaded from {found.File} ({found.Kind}), data in {found.Plugin.DataFolder}");
                return;
            }
            sender.Reply($"Plugins ({Plugins.Loaded.Count}): " + (Plugins.Loaded.Count == 0 ? "none"
                : string.Join("§r, ", Plugins.Loaded.Select(l => $"§a{l.Plugin.Name} v{l.Plugin.Version}"))));
            foreach (var (file, _) in Plugins.Failed)
                sender.Reply($"§c{Path.GetFileName(file)}: failed to load (see the console).");
        });
        Alias("plugins", "plugin", "[name]", "bedrokia.command.plugin");
        Add("list", "Lists the players online.", "", "bedrokia.command.list", (sender, _) =>
            sender.Reply($"{_players.Count}/{Config.MaxPlayers} players: {string.Join(", ", _players.Select(p => p.Name))}"));
        Add("seed", "Shows the world seed.", "", "bedrokia.command.seed", (sender, _) => sender.Reply($"Seed: {World.Generator.Seed}"));
        Add("me", "Describes an action in the chat.", "<action...>", "bedrokia.command.me", (sender, args) =>
        {
            if (args.Length == 0)
                throw new CommandUsageException();
            BroadcastMessage($"* {sender.Name} {string.Join(' ', args)}");
        });
        Add("tell", "Sends a private message.", "<player:player> <message...>", "bedrokia.command.tell", (sender, args) =>
        {
            if (args.Length < 2)
                throw new CommandUsageException();
            var message = string.Join(' ', args[1..]);
            foreach (var target in Targets(sender, args[0]))
            {
                target.SendMessage($"§7{sender.Name} whispers to you: {message}");
                sender.Reply($"§7You whisper to {target.Name}: {message}");
            }
        });
        Alias("msg", "tell", "<player:player> <message...>", "bedrokia.command.tell");
        Alias("w", "tell", "<player:player> <message...>", "bedrokia.command.tell");
        Add("spawn", "Teleports you to the world spawn.", "", "bedrokia.command.spawn", (sender, _) =>
        {
            var (x, y, z) = World.Spawn;
            Self(sender).Teleport(x + 0.5f, y, z + 0.5f);
        });

        Add("tps", "Shows the server's current performance (TPS, tick duration, memory).", "", "bedrokia.command.tps", (sender, _) =>
        {
            var snap = Performance.GetSnapshot();
            sender.Reply("§6--- Server Performance ---");
            sender.Reply($"§7TPS: {PerformanceTracker.FormatTps(snap.CurrentTps)} §7({snap.TickUsage:F1}%) [1m: {PerformanceTracker.FormatTps(snap.AverageTps1Min)}§7, 5m: {PerformanceTracker.FormatTps(snap.AverageTps5Min)}§7]");
            sender.Reply($"§7Tick Time: {PerformanceTracker.FormatMspt(snap.AverageTickMs)} §7(current: {PerformanceTracker.FormatMspt(snap.CurrentTickMs)}§7, target: 50.0ms)");
            sender.Reply($"§7Memory: §a{PerformanceTracker.FormatBytes(snap.GcTotalMemory)} §7/ §e{PerformanceTracker.FormatBytes(snap.ProcessWorkingSet)} §7(GC / Process)");
            var worldName = Config.LevelName;
            var chunkCount = World?.LoadedChunkCount ?? 0;
            sender.Reply($"§7World '{worldName}': §f{chunkCount} §7chunks, §f{TotalEntitiesCount} §7entities, §f{_players.Count}/{Config.MaxPlayers} §7players");
        });

        Add("timings", "Profiles server performance and subsystem timings.", "[action:on|off|reset|report]", "bedrokia.command.timings", (sender, args) =>
        {
            if (args.Length == 0)
            {
                if (Timings.IsEnabled || Timings.SampledTicks > 0)
                {
                    foreach (var line in Timings.GenerateReport().Split('\n'))
                        sender.Reply(line.TrimEnd('\r'));
                }
                else
                {
                    sender.Reply("§7Timings are currently §cdisabled§7. Use §6/timings on§7 to start profiling.");
                }
                return;
            }

            var sub = args[0].ToLowerInvariant();
            switch (sub)
            {
                case "on" or "start" or "enable":
                    Timings.Start();
                    sender.Reply("§aTimings collection enabled. Run §6/timings report§a after a while to inspect results.");
                    break;

                case "off" or "stop" or "disable":
                    Timings.Stop();
                    sender.Reply("§cTimings collection stopped. Run §6/timings report§c to view collected data or §6/timings reset§c to clear.");
                    break;

                case "reset" or "clear":
                    Timings.Reset();
                    sender.Reply("§aTimings data has been reset.");
                    break;

                case "report" or "paste" or "view":
                    if (Timings.SampledTicks == 0)
                    {
                        sender.Reply("§cNo timings data collected yet. Run §6/timings on§c and let the server tick.");
                        return;
                    }
                    foreach (var line in Timings.GenerateReport().Split('\n'))
                        sender.Reply(line.TrimEnd('\r'));
                    break;

                default:
                    sender.Reply("§cUsage: /timings [on|off|reset|report]");
                    break;
            }
        });

        Add("stop", "Stops the server cleanly.", "", "bedrokia.command.stop", (_, _) => Stop());
        Add("save-all", "Saves the world and the players now.", "", "bedrokia.command.saveall", (sender, _) =>
        {
            SaveWorld(wait: true);
            sender.Reply("World saved.");
        });
        Add("say", "Sends a message to every player.", "<message...>", "bedrokia.command.say", (sender, args) =>
        {
            if (args.Length == 0)
                throw new CommandUsageException();
            BroadcastMessage($"§d[{sender.Name}] {string.Join(' ', args)}");
        });
        Add("gamemode", "Changes a game mode (survival, creative, adventure, spectator).", "<mode:survival|creative|adventure|spectator|s|c|a|sp> [player:player] || <mode:int> [player:player]", "bedrokia.command.gamemode", (sender, args) =>
        {
            if (args.Length is 0 or > 2 || !TryParseGameMode(args[0], out var mode))
                throw new CommandUsageException();
            foreach (var target in args.Length == 2 ? Targets(sender, args[1]) : [Self(sender)])
            {
                target.SetGameMode(mode);
                target.SendMessage($"Your game mode has been updated to {mode}.");
                sender.Reply($"Set {target.Name}'s game mode to {mode}.");
            }
        });
        Alias("gm", "gamemode", "<mode:survival|creative|adventure|spectator|s|c|a|sp> [player:player] || <mode:int> [player:player]", "bedrokia.command.gamemode");
        Add("give", "Gives items to a player.", "<player:player> <item:item> [amount:int]", "bedrokia.command.give", (sender, args) =>
        {
            if (args.Length is < 2 or > 3)
                throw new CommandUsageException();
            var amount = args.Length == 3 ? Int(args[2], 1, 64 * 36) : 1;
            if (ItemStack.Of(args[1]) is not { } template)
            {
                sender.Reply($"§cUnknown item '{args[1]}'.");
                return;
            }
            foreach (var target in Targets(sender, args[0]))
            {
                var (packets, remaining) = target.Inventory.Add(template.Split(amount));
                target.Send([.. packets]);
                if (remaining > 0)
                    DropItem(template.Split(remaining), target.Position.X, target.Position.Y - 1, target.Position.Z);
                sender.Reply($"Gave {amount} {(template.Type.Name.StartsWith("minecraft:") ? template.Type.Name["minecraft:".Length..] : template.Type.Name)} to {target.Name}.");
            }
        });
        Add("clear", "Empties a player's inventory.", "[player:player]", "bedrokia.command.clear", (sender, args) =>
        {
            foreach (var target in args.Length > 0 ? Targets(sender, args[0]) : [Self(sender)])
            {
                target.Inventory.Main.Clear();
                target.Inventory.Armour.Clear();
                target.Inventory.Offhand.Clear();
                target.Send([.. target.Inventory.ContentPackets()]);
                sender.Reply($"Cleared the inventory of {target.Name}.");
            }
        });
        Add("tp", "Teleports a player to a player or to coordinates.", "<target:player> [destination:player] || <target:player> <position:pos> || <position:pos>", "bedrokia.command.tp", (sender, args) =>
        {
            switch (args.Length)
            {
                case 1: // sender -> player
                    if (Targets(sender, args[0]).FirstOrDefault() is { } to)
                        Teleport(sender, [Self(sender)], to);
                    break;
                case 2: // player -> player
                    if (Targets(sender, args[1]).FirstOrDefault() is { } destination)
                        Teleport(sender, Targets(sender, args[0]), destination);
                    break;
                case 3 or 4: // [player] x y z
                    var xyz = args[^3..];
                    foreach (var target in args.Length == 4 ? Targets(sender, args[0]) : [Self(sender)])
                    {
                        var (x, y, z) = target.Position;
                        var (tx, ty, tz) = (Coordinate(xyz[0], x), Coordinate(xyz[1], y - BedrockConnection.EyeHeight), Coordinate(xyz[2], z));
                        target.Teleport(tx, ty, tz);
                        sender.Reply($"Teleported {target.Name} to {tx:0.##}, {ty:0.##}, {tz:0.##}.");
                    }
                    break;
                default:
                    throw new CommandUsageException();
            }
        });
        Alias("teleport", "tp", "<target:player> [destination:player] || <target:player> <position:pos> || <position:pos>", "bedrokia.command.tp");
        Add("time", "Changes the time of day.", "<action:set|add> <value:day|noon|sunset|night|midnight|sunrise> || <action:set|add> <value:int>", "bedrokia.command.time", (sender, args) =>
        {
            if (args.Length != 2)
                throw new CommandUsageException();
            var value = args[1].ToLowerInvariant() switch
            {
                "day" => 1000,
                "noon" => 6000,
                "sunset" => 12000,
                "night" => 13000,
                "midnight" => 18000,
                "sunrise" => 23000,
                var n => Int(n, 0, int.MaxValue),
            };
            var world = Overworld(sender.Player?.World);
            world.Time = args[0].ToLowerInvariant() switch
            {
                "set" => world.Time - world.Time % 24000 + value,
                "add" => world.Time + value,
                _ => throw new CommandUsageException(),
            };
            BroadcastTime();
            sender.Reply($"Time is now {world.Time % 24000}.");
        });
        Add("setworldspawn", "Sets the world spawn to your position.", "", "bedrokia.command.setworldspawn", (sender, _) =>
        {
            var (x, y, z) = Self(sender).Position;
            var world = Overworld(Self(sender).World);
            world.Spawn = ((int)Math.Floor(x), (int)Math.Floor(y - BedrockConnection.EyeHeight), (int)Math.Floor(z));
            sender.Reply($"World spawn set to {world.Spawn}.");
        });

        Add("op", "Makes a player a server operator.", "<player:player>", "bedrokia.command.op", (sender, args) =>
        {
            if (args.Length != 1)
                throw new CommandUsageException();
            sender.Reply(Ops.Add(args[0]) ? $"Made {args[0]} a server operator." : $"{args[0]} is already an operator.");
            if (FindPlayer(args[0]) is { } player)
            {
                player.SendCommands();
                player.SendMessage("§eYou are now a server operator.");
            }
        });
        Add("deop", "Removes operator status from a player.", "<player:player>", "bedrokia.command.deop", (sender, args) =>
        {
            if (args.Length != 1)
                throw new CommandUsageException();
            sender.Reply(Ops.Remove(args[0]) ? $"{args[0]} is no longer an operator." : $"{args[0]} is not an operator.");
            FindPlayer(args[0])?.SendCommands();
        });
        Add("whitelist", "Manages the whitelist.", "<action:on|off|list> || <action:add|remove> <player:player>", "bedrokia.command.whitelist", (sender, args) =>
        {
            switch (args.Length > 0 ? args[0].ToLowerInvariant() : "")
            {
                case "on" or "off":
                    Config.Whitelist = args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
                    Config.Save();
                    sender.Reply($"Whitelist {(Config.Whitelist ? "enabled" : "disabled")}.");
                    break;
                case "add" when args.Length == 2:
                    sender.Reply(Whitelist.Add(args[1]) ? $"Added {args[1]} to the whitelist." : $"{args[1]} is already whitelisted.");
                    break;
                case "remove" when args.Length == 2:
                    sender.Reply(Whitelist.Remove(args[1]) ? $"Removed {args[1]} from the whitelist." : $"{args[1]} is not whitelisted.");
                    if (Config.Whitelist && !Ops.Contains(args[1]))
                        FindPlayer(args[1])?.Disconnect("You are not white-listed on this server.");
                    break;
                case "list":
                    sender.Reply($"Whitelist ({(Config.Whitelist ? "on" : "off")}): {string.Join(", ", Whitelist.Names)}");
                    break;
                default:
                    throw new CommandUsageException();
            }
        });
        Add("kick", "Disconnects a player.", "<player:player> [reason...]", "bedrokia.command.kick", (sender, args) =>
        {
            if (args.Length == 0)
                throw new CommandUsageException();
            foreach (var target in Targets(sender, args[0]))
            {
                target.Disconnect(args.Length > 1 ? string.Join(' ', args[1..]) : "Kicked by an operator.");
                sender.Reply($"Kicked {target.Name}.");
            }
        });
        Add("ban", "Bans a player by name.", "<player:player> [reason...]", "bedrokia.command.ban", (sender, args) =>
        {
            if (args.Length == 0)
                throw new CommandUsageException();
            Bans.Add(args[0]);
            FindPlayer(args[0])?.Disconnect(args.Length > 1 ? string.Join(' ', args[1..]) : "You are banned from this server.");
            sender.Reply($"Banned {args[0]}.");
        });
        Add("pardon", "Unbans a player.", "<player>", "bedrokia.command.pardon", (sender, args) =>
        {
            if (args.Length != 1)
                throw new CommandUsageException();
            sender.Reply(Bans.Remove(args[0]) ? $"Unbanned {args[0]}." : $"{args[0]} is not banned.");
        });
        Alias("unban", "pardon", "<player>", "bedrokia.command.pardon");
        Add("summon", "Spawns a mob at your position.", $"<mob:{string.Join('|', MobKind.ById.Keys)}>", "bedrokia.command.summon", (sender, args) =>
        {
            if (args.Length != 1)
                throw new CommandUsageException();
            
            var mobName = args[0].ToLowerInvariant().Replace("minecraft:", "");
            if (!MobKind.ById.TryGetValue(mobName, out var kind))
            {
                sender.Reply($"§cUnknown mob '{args[0]}'. Available mobs: {string.Join(", ", MobKind.ById.Keys)}");
                return;
            }
            
            var (x, y, z) = Self(sender).Position;
            if (Mobs.Spawn(kind, x, y - BedrockConnection.EyeHeight, z, Self(sender).World) is null)
            {
                sender.Reply(Config.Mobs ? "§cThe mob could not be summoned." : "§cMobs are off (mobs=off in server.properties).");
                return;
            }
            sender.Reply($"Summoned {kind.Id["minecraft:".Length..]}.");
        });
        Add("enchant", "Enchants the held item.", $"<enchantment:{string.Join('|', Enchanting.All.Select(e => e.Name))}> [level:int]", "bedrokia.command.enchant", (sender, args) =>
        {
            if (args.Length is < 1 or > 2)
                throw new CommandUsageException();
            
            var player = Self(sender);
            var held = player.Inventory.Held;
            if (held is null)
            {
                sender.Reply("§cYou must be holding an item to enchant.");
                return;
            }
            
            var enchant = Enchanting.ByIdOrName(args[0]);
            if (enchant is null)
            {
                sender.Reply($"§cUnknown enchantment '{args[0]}'. Available: {string.Join(", ", Enchanting.All.Select(e => e.Name))}");
                return;
            }
            
            var level = args.Length == 2 ? Int(args[1], 1, enchant.MaxLevel) : 1;
            
            var itemName = held.Type.Name.StartsWith("minecraft:") ? held.Type.Name["minecraft:".Length..] : held.Type.Name;
            if (itemName is not ("book" or "enchanted_book") && !enchant.Fits(itemName))
            {
                sender.Reply($"§c{enchant.Name} cannot be applied to {itemName}.");
                return;
            }
            
            var enchanted = held.AddEnchantment(enchant.Id, level);
            var slot = player.Inventory.SelectedSlot;
            player.Inventory.Main[slot] = enchanted;
            player.Send([.. player.Inventory.ContentPackets()]);
            
            sender.Reply($"Enchanted {itemName} with {enchant.Name} {level}.");
        });
        Add("xp", "Gives experience: a number of points, or levels with an L suffix (e.g. 30L).", "<points:int> [player:player] || <levels> [player:player]", "bedrokia.command.xp", (sender, args) =>
        {
            if (args.Length is 0 or > 2)
                throw new CommandUsageException();
            var levels = args[0].EndsWith('L') || args[0].EndsWith('l');
            var amount = Int(levels ? args[0][..^1] : args[0], 1, 100_000);
            foreach (var target in args.Length == 2 ? Targets(sender, args[1]) : [Self(sender)])
            {
                if (levels)
                    target.SetExperienceLevel(target.ExperienceLevel + amount);
                else
                    target.AddExperience(amount);
                sender.Reply($"Gave {amount}{(levels ? " levels" : " experience")} to {target.Name}.");
            }
        });
        Add("banlist", "Lists banned players.", "", "bedrokia.command.banlist", (sender, _) => sender.Reply($"Banned: {string.Join(", ", Bans.Names)}"));

        const string permUsage = "user <player:player> info || user <player:player> setgroup <group> || user <player:player> <action:add|remove> <permission>" +
            " || group <group> list || group <group> <action:add|remove> <permission> || group <group> setprefix <prefix:text> || group <group> setparent <parent>";
        Add("perm", "Manages permissions and groups.", permUsage, "bedrokia.command.permission", (sender, args) =>
        {
            if (args.Length < 2)
                throw new CommandUsageException();

            switch (args[0].ToLowerInvariant())
            {
                case "user":
                {
                    if (args.Length < 3)
                        throw new CommandUsageException();
                    var target = args[1];
                    var action = args[2].ToLowerInvariant();
                    switch (action)
                    {
                        case "info":
                        {
                            var group = Permissions.GetPlayerGroup(target);
                            var prefix = Permissions.GetPlayerPrefix(target);
                            var effective = Permissions.GetEffectivePermissions(target);
                            sender.Reply($"§6--- Permissions for {target} ---");
                            sender.Reply($"§7Group: §e{group}§7 (prefix: '{prefix}')");
                            sender.Reply($"§7Effective permissions ({effective.Count}): " + (effective.Count == 0 ? "none" : string.Join("§r, §a", effective)));
                            break;
                        }
                        case "setgroup" when args.Length == 4:
                        {
                            var group = args[3];
                            Permissions.SetPlayerGroup(target, group);
                            sender.Reply($"Set group of {target} to {group}.");
                            FindPlayer(target)?.SendCommands();
                            break;
                        }
                        case "add" when args.Length == 4:
                        {
                            var perm = args[3];
                            Permissions.AddPlayerPermission(target, perm);
                            sender.Reply($"Added permission '{perm}' to {target}.");
                            FindPlayer(target)?.SendCommands();
                            break;
                        }
                        case "remove" when args.Length == 4:
                        {
                            var perm = args[3];
                            Permissions.RemovePlayerPermission(target, perm);
                            sender.Reply($"Removed permission '{perm}' from {target}.");
                            FindPlayer(target)?.SendCommands();
                            break;
                        }
                        default:
                            throw new CommandUsageException();
                    }
                    break;
                }
                case "group":
                {
                    if (args.Length < 3)
                        throw new CommandUsageException();
                    var groupName = args[1];
                    var action = args[2].ToLowerInvariant();
                    switch (action)
                    {
                        case "list":
                        {
                            if (Permissions.Groups.TryGetValue(groupName, out var grp))
                            {
                                sender.Reply($"§6--- Group: {grp.Name} ---");
                                sender.Reply($"§7Prefix: '§r{grp.Prefix}§7', Priority: {grp.Priority}, Parent: {(grp.Parent ?? "none")}");
                                sender.Reply($"§7Permissions ({grp.Permissions.Count}): " + (grp.Permissions.Count == 0 ? "none" : string.Join("§r, §a", grp.Permissions)));
                            }
                            else
                            {
                                sender.Reply($"§cGroup '{groupName}' does not exist.");
                            }
                            break;
                        }
                        case "add" when args.Length == 4:
                        {
                            var perm = args[3];
                            Permissions.AddGroupPermission(groupName, perm);
                            sender.Reply($"Added permission '{perm}' to group {groupName}.");
                            foreach (var p in _players)
                            {
                                if (string.Equals(Permissions.GetPlayerGroup(p.Name), groupName, StringComparison.OrdinalIgnoreCase))
                                    p.SendCommands();
                            }
                            break;
                        }
                        case "remove" when args.Length == 4:
                        {
                            var perm = args[3];
                            Permissions.RemoveGroupPermission(groupName, perm);
                            sender.Reply($"Removed permission '{perm}' from group {groupName}.");
                            foreach (var p in _players)
                            {
                                if (string.Equals(Permissions.GetPlayerGroup(p.Name), groupName, StringComparison.OrdinalIgnoreCase))
                                    p.SendCommands();
                            }
                            break;
                        }
                        case "setprefix" when args.Length >= 4:
                        {
                            var rawPrefix = string.Join(' ', args[3..]).Trim('"');
                            var prefix = rawPrefix.Length > 0 && !rawPrefix.EndsWith(' ') ? rawPrefix + " " : rawPrefix;
                            var existing = Permissions.Groups.TryGetValue(groupName, out var g) ? g : null;
                            Permissions.CreateGroup(groupName, prefix, existing?.Priority ?? 0, existing?.Parent);
                            sender.Reply($"Set prefix of group {groupName} to '{prefix}'.");
                            break;
                        }
                        case "setparent" when args.Length == 4:
                        {
                            var parent = args[3];
                            var existing = Permissions.Groups.TryGetValue(groupName, out var g) ? g : null;
                            Permissions.CreateGroup(groupName, existing?.Prefix ?? "", existing?.Priority ?? 0, parent);
                            sender.Reply($"Set parent of group {groupName} to '{parent}'.");
                            foreach (var p in _players)
                                p.SendCommands();
                            break;
                        }
                        default:
                            throw new CommandUsageException();
                    }
                    break;
                }
                default:
                    throw new CommandUsageException();
            }
        });
        Alias("permission", "perm", permUsage, "bedrokia.command.permission");
    }
}

