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
using Bedrokia.Server.Commands;
using Bedrokia.Protocol.Login;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Ui.Forms;

namespace Bedrokia.Server.Network;

/// <summary>
/// Bedrock login sequence and in-game packet handling for one client.
/// Game-thread only: every method is called from the tick loop, so no locking is needed here.
/// </summary>
public sealed partial class BedrockConnection
{
    private enum Stage { NetworkSettings, Login, Handshake, ResourcePacks, ChunkRadius, Spawning, InGame, Closed }

    internal const ushort CompressionThreshold = 256;
    public const float EyeHeight = 1.62f;
    private const double MaxReach = 12;

    private readonly BedrokiaServer _server;
    private readonly IGameTransport _transport;
    private readonly BatchCodec _codec;
    private readonly HashSet<long> _sentChunks = [];
    private readonly HashSet<long> _requestedChunks = [];
    private Stage _stage = Stage.NetworkSettings;
    private int _viewRadius;
    private (int X, int Z) _centerChunk = (int.MinValue, int.MinValue);
    private bool _hasPendingMovement;
    private float _pendingPitch, _pendingYaw, _pendingX, _pendingY, _pendingZ;
    private readonly List<byte[]> _pendingOutgoing = [];
    // Batches ready to send, shared by several players, and how many packets of _pendingOutgoing go before each.
    private readonly List<(int Before, byte[] Batch)> _pendingBatches = [];

    internal BedrockConnection(BedrokiaServer server, IGameTransport transport, long entityId)
    {
        _server = server;
        _transport = transport;
        _codec = new BatchCodec(withHeader: false); // NetherNet: no 0xFE header, DTLS encrypts the connection
        EntityId = entityId;
        Inventory.Player = this;
        Inventory.Rejected = reason => _server.Logger.Debug($"{Name}: {reason}");
        Inventory.Accepted = summary => _server.Logger.Debug($"{Name}: {summary}");
        RegisterHandlers();
    }

    public BedrokiaServer Server => _server;

    public PlayerIdentity? Identity { get; internal set; }
    public PlayerInfo? Info { get; internal set; }
    public string Name => Identity?.Name ?? _transport.RemoteEndPoint.ToString();
    public long EntityId { get; }
    public bool IsInGame { get => _stage == Stage.InGame; internal set => _stage = value ? Stage.InGame : Stage.Closed; }
    public System.Net.IPEndPoint RemoteEndPoint => _transport.RemoteEndPoint;

    /// <summary>Eye position as reported by the client.</summary>
    public (float X, float Y, float Z) Position { get; internal set; }
    public float Pitch { get; internal set; }
    public float Yaw { get; internal set; }

    /// <summary>Chunk the player stands in.</summary>
    public (int X, int Z) ChunkPosition => ((int)Math.Floor(Position.X) >> 4, (int)Math.Floor(Position.Z) >> 4);

    public int ViewRadius => _viewRadius;

    public void SendMessage(string message) => Send(Packets.Text(TextType.Raw, message));

    private const uint PacketViolationWarningId = 156;

    // The client says which packet it could not read before it disconnects: the only trace of such a bug.
    private void OnPacketViolationWarning(ref BedrockReader reader)
    {
        var type = reader.VarInt32();
        var severity = reader.VarInt32();
        var packet = reader.VarInt32();
        var context = reader.Remaining > 0 ? reader.String() : "";
        _server.Logger.Warn($"{Name}: the client rejected packet {packet} (violation {type}, severity {severity}): {context}");
    }

    public bool IsOp => _server.Ops.Contains(Name);

    public string Prefix => _server.Permissions.GetPlayerPrefix(Name);

    public bool HasPermission(string? permission) => _server.Permissions.HasPermission(Name, permission, IsOp);

    public CommandSender CommandSender => new(Name, IsOp, SendMessage, this);

    /// <summary>Sends the command list this player may use (call again after op/deop or perm change).</summary>
    public void SendCommands() =>
        Send(new BedrockWriter().VarUInt32(CommandManager.SetCommandsEnabledId).Bool(true).ToArray(),
            _server.Commands.AvailableCommandsPacket(CommandSender));

    /// <summary>Moves the player (feet position) and loads the chunks around the destination.</summary>
    public void Teleport(float x, float y, float z)
    {
        Position = (x, y + EyeHeight, z);
        Array.Clear(_positionHistory); // a teleport is not a speed
        _hasPendingMovement = false; // a move of before the teleport would undo it
        var packet = Packets.MovePlayer(EntityId, x, y + EyeHeight, z, 0, 0, 0, teleport: true, onGround: false);
        Send(packet);
        _server.BroadcastInExcept(World, this, packet);
        UpdateChunks(ChunkPosition.X, ChunkPosition.Z);
    }

    /// <summary>Shows <paramref name="message"/> on the client's disconnection screen and closes the connection.</summary>
    public void Disconnect(string message, int reason = DisconnectReason.Kicked)
    {
        if (_stage == Stage.Closed)
            return;
        if (reason == DisconnectReason.Kicked && Server?.Events is { HasPlayerKick: true } kickEvents)
        {
            var kickEvent = new PlayerKickEvent(this, message);
            if (!kickEvents.OnPlayerKick(kickEvent))
                return;
            message = kickEvent.Reason;
        }
        if (_codec.CompressionEnabled) // the client cannot read game packets before NetworkSettings
            Send(Packets.Disconnect(reason, message));
        FlushOutgoing();
        _transport.Disconnect(message);
    }

    internal void OnBatchReceived(byte[] batch)
    {
        if (_stage == Stage.Closed)
            return;
        try
        {
            _codec.DecodePackets(batch, (rented, len) => _server.EnqueueInboundPacket(this, rented, len));
        }
        catch (InvalidDataException e)
        {
            _server.Logger.Warn($"{Name}: protocol error: {e.Message}");
            _server.RunOnMainThread(() => Disconnect("Protocol error.", DisconnectReason.Unknown));
        }
    }

    internal void HandleBatch(byte[] batch)
    {
        if (_stage == Stage.Closed)
            return;
        try
        {
            foreach (var packet in _codec.Decode(batch))
            {
                if (_stage == Stage.Closed)
                    break;
                HandlePacket(packet, packet.Length);
            }
        }
        catch (InvalidDataException e)
        {
            _server.Logger.Warn($"{Name}: protocol error: {e.Message}");
            Disconnect("Protocol error.", DisconnectReason.Unknown);
        }
        catch (LoginException e)
        {
            _server.Logger.Info($"{_transport.RemoteEndPoint}: login refused: {e.Message}");
            Disconnect(e.Message, DisconnectReason.NotAuthenticated);
        }
    }

    internal void OnClosed()
    {
        _stage = Stage.Closed;
        foreach (var key in _sentChunks)
        {
            var (cx, cz) = World.UnpackChunkKey(key);
            if (World.LoadedChunk(cx, cz) is { } chunk)
                chunk.Viewers.Remove(this);
        }
        _sentChunks.Clear();
        _requestedChunks.Clear();
        _pendingOutgoing.Clear();
        _pendingBatches.Clear();
        CloseAllForms(FormCancelReason.Disconnected);
        DduiSession.CloseAll();
    }

    internal void HandlePacket(byte[] packet, int length)
    {
        if (_stage == Stage.Closed)
            return;
        try
        {
            var span = packet.AsSpan(0, length);
            var reader = new BedrockReader(span);
            var id = reader.VarUInt32() & 0x3FF; // low 10 bits; the rest are sub-client ids
            if (Dead && NotWhenDead.Contains(id)) // before the plugins see it
                return;
            if (Server?.Events is { HasDataPacketReceive: true } rcvEvents)
            {
                var rcvEvent = new DataPacketReceiveEvent(this, id, packet, length);
                if (!rcvEvents.OnDataPacketReceive(rcvEvent))
                    return;
            }
        switch (_stage, id)
        {
            case (Stage.NetworkSettings, PacketId.RequestNetworkSettings):
                OnRequestNetworkSettings(reader.Int32BE());
                break;
            case (Stage.Login, PacketId.Login):
            {
                reader.Int32BE(); // protocol, already checked
                OnLogin(reader.ByteArray());
                break;
            }
            case (Stage.Handshake, PacketId.ClientToServerHandshake):
                CompleteLogin();
                break;
            case (Stage.ResourcePacks, PacketId.ResourcePackClientResponse):
                OnResourcePackResponse(ref reader);
                break;
            case (Stage.ResourcePacks, ResourcePacks.ChunkRequestId):
            {
                var packId = reader.String();
                var index = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(reader.Bytes(4));
                if (_server.ResourcePacks.ById(packId) is { } pack && ResourcePacks.ChunkPacket(pack, index) is { } chunk)
                    Send(chunk);
                break;
            }
            case (_, PacketId.RequestChunkRadius) when _stage >= Stage.ChunkRadius && _stage < Stage.InGame:
                OnRequestChunkRadius(reader.VarInt32());
                break;
            case (Stage.Spawning, PacketId.SetLocalPlayerAsInitialised):
                _stage = Stage.InGame;
                _server.OnPlayerJoined(this);
                break;
            case (Stage.InGame, _):
                HandleInGamePacket(id, ref reader);
                break;
            case (Stage.NetworkSettings or Stage.Login or Stage.Handshake, _):
                throw new InvalidDataException($"Unexpected packet {id} during login.");
            default:
                // ponytail: other in-game packets are ignored until their feature exists; logged once each to spot gaps.
                if (_ignoredPackets.Add(id))
                    _server.Logger.Debug($"{Name}: ignored packet id {id}");
                break;
        }
        }
        catch (InvalidDataException e)
        {
            _server.Logger.Warn($"{Name}: protocol error: {e.Message}");
            Disconnect("Protocol error.", DisconnectReason.Unknown);
        }
        catch (LoginException e)
        {
            _server.Logger.Info($"{_transport.RemoteEndPoint}: login refused: {e.Message}");
            Disconnect(e.Message, DisconnectReason.NotAuthenticated);
        }
    }

    private void Handle(byte[] packet) => HandlePacket(packet, packet.Length);

    private delegate void PacketHandler(ref BedrockReader reader);

    private const uint NetworkStackLatencyId = 115;
    private long _pingSent = -1;
    private long _pingSentAt;

    /// <summary>The round trip to the client in milliseconds (measured every 5 s), -1 before the first measure.</summary>
    public int Ping { get; private set; } = -1;

    // NetworkStackLatency (gophertunnel): a timestamp the client sends back. Sent as a multiple of 1000, as PocketMine:
    // some clients answer it multiplied by 1000.
    internal long PingSent => _pingSent;

    internal void MeasurePing()
    {
        _pingSent = Random.Shared.NextInt64(1, 1_000_000) * 1000;
        _pingSentAt = Environment.TickCount64;
        Send(new BedrockWriter().VarUInt32(NetworkStackLatencyId).Int64(_pingSent).Bool(true).ToArray());
    }

    private void OnNetworkStackLatency(ref BedrockReader reader)
    {
        var timestamp = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(reader.Bytes(8));
        if (_pingSent < 0 || timestamp != _pingSent && timestamp != _pingSent * 1000 && timestamp / 1000 != _pingSent)
            return;
        Ping = (int)(Environment.TickCount64 - _pingSentAt);
        _pingSent = -1;
    }

    private readonly Dictionary<uint, PacketHandler?> _handlers = [];

    // Moving, building, using, taking, throwing, commands: nothing of this on the death screen.
    private static readonly HashSet<uint> NotWhenDead =
    [
        PacketId.PlayerAuthInput, PacketId.PlayerAction, PacketId.InventoryTransaction, PacketId.ItemStackRequest, PacketId.MobEquipment,
        PacketId.Interact, PacketId.CommandRequest, PacketId.BlockActorData, PacketId.BlockPickRequest, PacketId.BookEdit,
        PacketId.LecternUpdate, ToggleCrafterSlotId, PacketId.Emote,
    ];

    private void RegisterHandlers()
    {
        _handlers[PacketViolationWarningId] = OnPacketViolationWarning;
        _handlers[PacketId.ActorEvent] = null;
        _handlers[PacketId.AdventureSettings] = null;
        _handlers[PacketId.Animate] = null;
        _handlers[PacketId.AnvilDamage] = null;
        _handlers[PacketId.BlockActorData] = OnBlockActorData;
        _handlers[PacketId.BlockPickRequest] = OnBlockPickRequest;
        _handlers[PacketId.BookEdit] = OnBookEdit;
        _handlers[PacketId.BossEvent] = null;
        _handlers[PacketId.ClientCacheBlobStatus] = OnClientCacheBlobStatus;
        _handlers[PacketId.CommandRequest] = OnCommandRequest;
        _handlers[PacketId.ContainerClose] = OnContainerClose;
        _handlers[PacketId.Emote] = OnEmote;
        _handlers[PacketId.EmoteList] = null;
        _handlers[PacketId.FilterText] = null;
        _handlers[PacketId.Interact] = OnInteract;
        _handlers[MapInfoRequestId] = OnMapInfoRequest;
        _handlers[PacketId.InventoryTransaction] = OnInventoryTransactionPacket;
        _handlers[PacketId.ItemStackRequest] = OnItemStackRequest;
        _handlers[PacketId.LecternUpdate] = OnLecternUpdate;
        _handlers[ToggleCrafterSlotId] = OnToggleCrafterSlot;
        _handlers[PositionTrackingRequestId] = OnPositionTrackingRequest;
        _handlers[PacketId.MobEquipment] = OnMobEquipment;
        _handlers[PacketId.ModalFormResponse] = OnModalFormResponse;
        _handlers[PacketId.ServerSettingsRequest] = OnServerSettingsRequest;
        _handlers[PacketId.ServerboundDataStore] = OnServerboundDataStore;
        _handlers[PacketId.MovePlayer] = null;
        _handlers[PacketId.NPCRequest] = OnNPCRequest;
        _handlers[PacketId.PlayerAction] = OnPlayerAction;
        _handlers[PacketId.PlayerAuthInput] = OnPlayerAuthInput;
        _handlers[ToggleArmourVisibilityId] = OnToggleArmourVisibility;
        _handlers[PacketId.PlayerSkin] = OnPlayerSkin;
        _handlers[PacketId.RequestAbility] = OnRequestAbility;
        _handlers[PacketId.RequestChunkRadius] = OnRequestChunkRadiusPacket;
        _handlers[PacketId.Respawn] = OnRespawnPacket;
        _handlers[PacketId.SetPlayerFurnaceOptions] = null;
        _handlers[PacketId.SetPlayerInventoryOptions] = null;
        _handlers[PacketId.SubChunkRequest] = OnSubChunkRequest;
        _handlers[PacketId.Text] = OnTextPacket;
        _handlers[NetworkStackLatencyId] = OnNetworkStackLatency;
        _handlers[PacketId.ServerBoundLoadingScreen] = OnServerBoundLoadingScreen;
        _handlers[PacketId.ServerBoundDiagnostics] = OnServerBoundDiagnostics;
    }

    internal void HandleInGamePacket(uint id, ref BedrockReader reader)
    {
        if (_handlers.TryGetValue(id, out var handler))
        {
            handler?.Invoke(ref reader);
        }
        else
        {
            if (_ignoredPackets.Add(id))
                _server.Logger.Debug($"{Name}: ignored packet id {id}");
        }
    }

    private void OnBlockActorData(ref BedrockReader reader)
    {
        if (reader.Remaining == 0)
            return;
        var (x, y, z) = (reader.VarInt32(), reader.VarInt32(), reader.VarInt32());
        OnSignText(x, y, z, reader.Bytes(reader.Remaining));
    }

    private void OnBlockPickRequest(ref BedrockReader reader)
    {
        if (reader.Remaining == 0)
            return;
        OnBlockPick(reader.VarInt32(), reader.VarInt32(), reader.VarInt32());
    }

    private void OnClientCacheBlobStatus(ref BedrockReader reader)
    {
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnCommandRequest(ref BedrockReader reader)
    {
        _server.Commands.Dispatch(CommandSender, reader.String());
    }

    private void OnContainerClose(ref BedrockReader reader)
    {
        var window = reader.Byte();
        var type = reader.Byte();
        // As PocketMine (InventoryManager::onClientRemoveWindow): every close is answered, even the client's answer to a
        // close the server sent (it then acts as if it closed the window itself and waits for the answer: without it no
        // window opens any more). That answer only confirms: the server closed it already, and may have opened the next
        // window since (a menu leading to another), which stays open.
        var confirming = window == _closingWindow && _server.CurrentTick - _closingTick <= 40;
        if (window == _closingWindow)
            _closingWindow = -1;
        if (IsContainerWindow(window))
            _closeAskedTick = -1;
        if (window == _shownWindow)
            _shownWindow = -1;
        if (!confirming)
        {
            _inventoryOpen = false;
            if (window == 0xFF) // sent when a window opens while the chat is open (Dragonfly ContainerCloseHandler)
                OnWindowRefused();
            // Closed late, after the next one opened, or the inventory left while a menu opens: that one stays.
            else if (IsContainerWindow(window) ? window == WindowContainer : window != 0 || _menu is null && OpenContainerAt is null)
                CloseContainer(notifyClient: false);
            foreach (var stack in Inventory.ReturnCraftingItems())
                _server.DropItem(stack, Position.X, Position.Y - EyeHeight + 0.5f, Position.Z, world: World);
        }
        // Window 0xFF: the client closing its own crafting grid or creative screen, which it never opened through the
        // server: no answer, it rejects one (Dragonfly ContainerCloseHandler).
        if (window != 0xFF)
            Send(InventoryPackets.ContainerClose(window, window == InventoryPackets.WindowCraftingTable
                ? InventoryPackets.ContainerTypeWorkbench : window == 0 ? type : _windowTypes.GetValueOrDefault(window, type), serverInitiated: false));
        Send([.. Inventory.ContentPackets(newIds: false)]);
    }

    private void OnEmote(ref BedrockReader reader)
    {
        if (reader.Remaining == 0)
            return;
        reader.VarUInt64(); // claimed runtime id: ignored, a player can only emote as itself
        var emoteId = reader.String();
        reader.VarUInt32(); // length in ticks
        reader.String(); // xuid
        reader.String(); // platform id
        var flags = reader.Remaining > 0 ? reader.Byte() : (byte)0;
        // Dragonfly session/handler_emote.go: one emote per second, so a client cannot flood every other player.
        if (emoteId.Length > 64 || _server.CurrentTick - _lastEmoteTick < BedrokiaServer.TicksPerSecond)
            return;
        if (Server?.Events is { HasPlayerEmote: true } emoteEvs)
        {
            var emoteEv = new PlayerEmoteEvent(this, emoteId, flags);
            if (!emoteEvs.OnPlayerEmote(emoteEv)) return;
        }
        _lastEmoteTick = _server.CurrentTick;
        _server.BroadcastInExcept(World, this, Packets.Emote((ulong)EntityId, emoteId, flags));
    }

    private long _lastEmoteTick = long.MinValue / 2;

    private void OnInteract(ref BedrockReader reader)
    {
        var action = reader.Byte();
        if (action == 3) // leave vehicle
        {
            _server.Vehicles.Dismount(this);
            return;
        }
        if (action == InventoryPackets.InteractOpenInventory && Riding is Entities.Vehicle { Items: not null } boat)
        {
            OpenCartWindow(boat);
            return;
        }
        // Asked again after a second, the client did not open it (it cannot ask with the inventory on screen).
        if (action == InventoryPackets.InteractOpenInventory && (!_inventoryOpen || Environment.TickCount64 - _inventoryOpenedAt > 1000))
        {
            _inventoryOpen = true;
            _spearSince = null;
            _inventoryOpenedAt = Environment.TickCount64;
            Send(OpenWindow(0, InventoryPackets.ContainerTypeInventory,
                (int)Position.X, (int)Position.Y, (int)Position.Z));
        }
    }

    private void OnInventoryTransactionPacket(ref BedrockReader reader)
    {
        OnInventoryTransaction(ref reader);
    }

    private void OnItemStackRequest(ref BedrockReader reader)
    {
        Send([.. Inventory.HandleRequests(ref reader, GameMode, DropFromHand)]);
        RefreshEnchantOptions();
        SyncOpenContainer();
    }

    private void OnMobEquipment(ref BedrockReader reader)
    {
        reader.VarUInt64();
        SkipItemInstance(ref reader);
        reader.Byte();
        var hotbar = reader.Byte();
        if (reader.Byte() == InventoryPackets.WindowInventory && hotbar < 9)
        {
            if (hotbar != Inventory.SelectedSlot)
            {
                var oldSlot = Inventory.SelectedSlot;
                if (_server.Events.HasPlayerHeldSlotChange)
                {
                    var ev = new PlayerHeldSlotChangeEvent(this, oldSlot, hotbar);
                    if (!_server.Events.OnPlayerHeldSlotChange(ev))
                    {
                        Send(InventoryPackets.MobEquipment(EntityId, Inventory.Held, oldSlot, oldSlot, InventoryPackets.WindowInventory));
                        return;
                    }
                    hotbar = (byte)ev.NewSlot;
                }
                Inventory.SelectedSlot = hotbar;
            }
        }
    }



    private void OnNPCRequest(ref BedrockReader reader)
    {
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnPlayerAction(ref BedrockReader reader)
    {
        if (reader.Remaining == 0)
            return;
        reader.VarUInt64();
        var action = reader.VarInt32();
        var x = reader.Remaining > 0 ? reader.VarInt32() : 0;
        var y = reader.Remaining > 0 ? reader.VarUInt32() : 0;
        var z = reader.Remaining > 0 ? reader.VarInt32() : 0;
        if (reader.Remaining >= 3)
        {
            reader.VarInt32();
            reader.VarUInt32();
            reader.VarInt32();
        }
        var face = reader.Remaining > 0 ? reader.VarInt32() : 0;
        OnBlockAction(action, x, (int)y, z, face);
    }

    private long _lastSkinTick = long.MinValue / 2;

    private void OnPlayerSkin(ref BedrockReader reader)
    {
        var bytes = reader.Bytes(reader.Remaining).ToArray();
        if (Server?.Events is { HasPlayerChangeSkin: true } skinEvs)
        {
            var skinEv = new PlayerChangeSkinEvent(this, bytes);
            if (!skinEvs.OnPlayerChangeSkin(skinEv)) return;
        }
        // One change per second: every other player gets the whole image.
        if (Info is null || _server.CurrentTick - _lastSkinTick < BedrokiaServer.TicksPerSecond)
            return;
        _lastSkinTick = _server.CurrentTick;
        try
        {
            var skin = new BedrockReader(bytes);
            skin.Bytes(16); // UUID: always the sender's own
            Info = Info with { Skin = PlayerPackets.Skin(ref skin) };
        }
        catch (InvalidDataException e)
        {
            _server.Logger.Warn($"{Name}: skin change ignored: {e.Message}");
            return;
        }
        _server.BroadcastExcept(this, PlayerPackets.PlayerSkin(Info));
    }

    private void OnRequestAbility(ref BedrockReader reader)
    {
        if (reader.Remaining == 0)
            return;
        reader.VarInt32();
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnRequestChunkRadiusPacket(ref BedrockReader reader)
    {
        OnRequestChunkRadius(reader.VarInt32());
    }

    private void OnRespawnPacket(ref BedrockReader reader)
    {
        OnRespawnRequest(ref reader);
    }

    private void OnSubChunkRequest(ref BedrockReader reader)
    {
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnTextPacket(ref BedrockReader reader)
    {
        OnText(ref reader);
    }

    private void OnServerBoundLoadingScreen(ref BedrockReader reader)
    {
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnServerBoundDiagnostics(ref BedrockReader reader)
    {
        _ = reader.Bytes(reader.Remaining);
    }

    private void OnRequestNetworkSettings(int protocol)
    {
        if (protocol != ProtocolInfo.Version)
        {
            _server.Logger.Info($"{_transport.RemoteEndPoint}: refused protocol {protocol} (supported: {ProtocolInfo.Version}).");
            Send(Packets.PlayStatus(protocol < ProtocolInfo.Version ? PlayStatus.LoginFailedClient : PlayStatus.LoginFailedServer));
            _transport.Disconnect("incompatible version");
            return;
        }
        Send(Packets.NetworkSettings(CompressionThreshold));
        _codec.EnableCompression(CompressionThreshold);
        _stage = Stage.Login;
    }

    private void OnLogin(ReadOnlySpan<byte> request)
    {
        var keys = _server.AuthKeys;
        if (_server.Config.OnlineMode && keys is null)
            throw new LoginException("The server cannot reach Xbox Live right now. Try again in a minute.");

        var identity = LoginRequest.Verify(request, keys, DateTimeOffset.UtcNow);
        // NetherNet has no game-layer encryption: tie the login to the key the WebRTC identity proved,
        // otherwise a captured Login packet could be replayed.
        if (_transport.PeerPublicKey is { } peerKey
            && !peerKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(identity.ClientKey.ExportSubjectPublicKeyInfo()))
            throw new LoginException("Login does not match the connection identity.");
        if (_transport.PeerPublicKey is null && _server.Config.OnlineMode)
            throw new LoginException("An Xbox Live identity is required to join this server.");

        Identity = identity;
        byte[] skin;
        try
        {
            skin = PlayerPackets.Skin(identity.ClientData);
        }
        catch (InvalidDataException e)
        {
            throw new LoginException($"Your skin could not be read ({e.Message}).");
        }
        var platform = identity.ClientData.TryGetProperty("DeviceOS", out var os) && os.TryGetInt32(out var value) ? value : 0;
        Info = new PlayerInfo(identity.Uuid, EntityId, identity.Name, identity.Xuid, platform, skin);

        if (_server.AdmissionRefusal(identity.Name) is { } refusal)
        {
            _server.Logger.Info($"{identity.Name} was refused: {refusal}");
            Disconnect(refusal);
            return;
        }
        if (!_server.TryReserveSlot(this))
        {
            Send(Packets.PlayStatus(PlayStatus.LoginFailedServerFull));
            _transport.Disconnect("server full");
            return;
        }
        _server.Logger.Info($"{Identity.Name} ({(Identity.Authenticated ? "xuid " + Identity.Xuid : "not authenticated")}) is logging in from {_transport.RemoteEndPoint} (NetherNet).");

        CompleteLogin(); // DTLS already encrypts the connection: no game-layer encryption handshake
    }

    private void CompleteLogin()
    {
        if (_server.Events.HasPlayerLogin)
        {
            var loginEv = new PlayerLoginEvent(this);
            if (!_server.Events.OnPlayerLogin(loginEv))
            {
                Disconnect(loginEv.KickReason);
                return;
            }
        }
        _stage = Stage.ResourcePacks;
        Send(Packets.PlayStatus(PlayStatus.LoginSuccess), _server.ResourcePacks.InfoPacket(_server.Config.ForceResourcePacks));
        // While the client deals with resource packs, its chunks get ready where it logged off.
        if (!_server.Config.RejoinAtSpawn && PlayerData.Read(Identity!.Uuid) is { } saved && _server.WorldOf(saved) is { } world)
            _server.Preload(world, (int)Math.Floor(saved.X) >> 4, (int)Math.Floor(saved.Z) >> 4, Math.Min(_server.Config.ViewDistance, 6));
    }

    // Response (0 refused, 1 send packs, 2 all downloaded, 3 completed), its name, and for 1 the packs to send.
    private void OnResourcePackResponse(ref BedrockReader reader)
    {
        // gophertunnel ResourcePackClientResponse (protocol 2225): varuint response, its name ("downloading"...), then for
        // "send packs" a varuint-counted list of the packs to download.
        var response = reader.VarUInt32();
        if (reader.Remaining > 0)
            reader.String(); // the response's name
        var packIds = new List<string>();
        if (response == 1 && reader.Remaining > 0)
            for (var count = reader.VarUInt32(); count > 0; count--)
                packIds.Add(reader.String());
        if (Server?.Events is { HasResourcePackClientResponse: true } rpEvs)
            rpEvs.OnResourcePackClientResponse(new ResourcePackClientResponseEvent(this, (byte)response, packIds));
        var required = _server.Config.ForceResourcePacks;
        switch (response)
        {
            case 0: // refused
                if (required && _server.ResourcePacks.All.Count > 0)
                    Disconnect("This server requires its resource packs.");
                else
                    Send(_server.ResourcePacks.StackPacket(required));
                break;
            case 1: // send packs: one data info each, then the client asks for the chunks
            {
                var sent = 0;
                foreach (var packId in packIds)
                    if (_server.ResourcePacks.ById(packId) is { } pack)
                    {
                        Send(ResourcePacks.DataInfoPacket(pack));
                        sent++;
                    }
                if (sent == 0)
                    Send(_server.ResourcePacks.StackPacket(required));
                break;
            }
            case 2: // all downloaded (or nothing to download)
                Send(_server.ResourcePacks.StackPacket(required));
                break;
            case 3: // stack finished
            {
                _stage = Stage.ChunkRadius;
                var saved = PlayerData.Read(Identity!.Uuid);
                var savedWorld = saved is null || _server.Config.RejoinAtSpawn ? null : _server.WorldOf(saved);
                _world = savedWorld;
                var world = World;
                var spawn = _server.World.Spawn;
                Position = (spawn.X + 0.5f, spawn.Y + EyeHeight, spawn.Z + 0.5f);
                GameMode = _server.Config.GameMode;
                if (saved is not null)
                {
                    if (savedWorld is not null) // else the spawn
                        Position = (saved.X, saved.Y + EyeHeight, saved.Z); // saved at the feet, Position is the eyes
                    if (!_server.Config.ForceGameMode)
                        GameMode = saved.GameMode;
                    Inventory.SelectedSlot = Math.Clamp(saved.SelectedSlot, 0, 8);
                    PlayerData.Load(Inventory.Main, saved.Main);
                    PlayerData.Load(Inventory.Armour, saved.Armour);
                    PlayerData.Load(Inventory.Offhand, saved.Offhand);
                    if (saved.EnderChest is { } ender)
                        PlayerData.Load(Inventory.EnderChest, ender);
                    ExperienceLevel = Math.Max(0, saved.Level);
                    ExperienceProgress = Math.Clamp(saved.Progress, 0, 1);
                    HideArmour = saved.HideArmour;
                }
                Send(
                    Packets.JigsawStructureData(),
                    Blocks.VoxelShapesPacket,
                    Packets.StartGame(new Packets.StartGameData(
                        EntityId, (int)GameMode,
                        Position.X, Position.Y, Position.Z,
                        spawn.X, spawn.Y, spawn.Z,
                        _server.Config.LevelName, _server.Overworld(world).Time, (int)_server.Config.Difficulty, world.Settings.DaylightCycle, world.Dimension,
                        Game.Custom.Blocks.CustomBlockRegistry.GetDefinitions(), _server.Config.HideArmourButton)),
                    Items.RegistryPacket,
                    Entities.ActorIdentifiers.Packet,
                    Biome.DefinitionListPacket);
                Send(Entities.ActorProperties.Packets);
                foreach (var properties in Game.Custom.Entities.CustomEntityRegistry.GetSyncPropertiesNbt())
                    Send(Packets.SyncActorProperty(properties));
                break;
            }
            default:
                throw new InvalidDataException($"Unknown resource pack response {response}.");
        }
    }

    private void OnRequestChunkRadius(int requested)
    {
        var clamped = Math.Clamp(requested, 2, _server.Config.ViewDistance);
        if (Server?.Events is { HasPlayerViewDistanceChange: true } vdEvs)
        {
            var ev = new PlayerViewDistanceChangeEvent(this, clamped);
            vdEvs.OnPlayerViewDistanceChange(ev);
            clamped = Math.Clamp(ev.NewDistance, 2, _server.Config.ViewDistance);
        }
        _viewRadius = clamped;
        Send(Packets.ChunkRadiusUpdated(_viewRadius));
        _centerChunk = (int.MinValue, int.MinValue);
        UpdateChunks(ChunkPosition.X, ChunkPosition.Z);
    }

    // Pitch, yaw, position (eyes), move vector, head yaw, ... (only the start is read).
    internal void OnPlayerAuthInput(ref BedrockReader reader)
    {
        var pitch = reader.Float32();
        var yaw = reader.Float32();
        var x = reader.Float32();
        var y = reader.Float32();
        var z = reader.Float32();
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(pitch) || !float.IsFinite(yaw))
            throw new InvalidDataException("Invalid position.");

        // Just after a dimension change the client still reports positions of the old dimension: ignore them.
        if (_portalCooldown > 0 && !_arrived && Math.Abs(x - Position.X) + Math.Abs(y - Position.Y) + Math.Abs(z - Position.Z) > 8)
            return;
        _arrived = true;
        if (Frozen && Math.Abs(x - Position.X) + Math.Abs(z - Position.Z) + Math.Abs(y - Position.Y) > 0.5)
        {
            Teleport(Position.X, Position.Y - EyeHeight, Position.Z);
            return;
        }
        var moved = Math.Abs(x - Position.X) + Math.Abs(y - Position.Y) + Math.Abs(z - Position.Z) > 0.001
                    || Math.Abs(pitch - Pitch) + Math.Abs(yaw - Yaw) > 0.1;
        TrackFall(Position.Y, y); // every packet, so that landing is seen even when the player then stands still
        if (Dead)
            return; // killed by that fall: the rest of the packet (blocks broken, items moved) does not count

        if (_server.IsTicking)
        {
            _hasPendingMovement = true;
            _pendingPitch = pitch;
            _pendingYaw = yaw;
            _pendingX = x;
            _pendingY = y;
            _pendingZ = z;
        }
        else
        {
            ApplyMovement(pitch, yaw, x, y, z);
        }

        if (reader.Remaining == 0)
            return; // short form (tests)

        // Rest of PlayerAuthInput (gophertunnel packet/player_auth_input.go, MIT): this is where a modern client
        // reports block breaking, item use and some inventory requests.
        var moveX = reader.Float32();
        var moveZ = reader.Float32();
        _headYaw = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(reader.Bytes(4));
        if (Riding is not null)
            _server.Vehicles.RiderInput(this, x, y, z, yaw, moveX, moveZ);
        var flags = reader.VarUInt32();
        bool sneaking = false, missedSwing = false;
        _onGround = false;
        for (var i = 0; i < flags; i++)
            switch (reader.VarInt32())
            {
                case InputFlagSneaking: sneaking = true; break;
                case InputFlagStartJumping:
                    if (_server.Events.HasPlayerToggleAction)
                        _server.Events.OnPlayerToggleAction(new PlayerToggleActionEvent(this, ToggleActionType.Jump, true));
                    break;
                case InputFlagMissedSwing: missedSwing = true; break;
                case 6 when Riding is Entities.Mob mount: mount.DriveUp = 1; break; // InputFlagJumping
                case InputFlagVerticalCollision: _onGround = true; break;
                case InputFlagStartFlying:
                    if (!_flying)
                    {
                        if (Server?.Events is not { HasPlayerToggleFlight: true } flyEvs || flyEvs.OnPlayerToggleFlight(new PlayerToggleFlightEvent(this, true)))
                            _flying = true;
                    }
                    break;
                case InputFlagStopFlying:
                    if (_flying)
                    {
                        if (Server?.Events is not { HasPlayerToggleFlight: true } flyEvs || flyEvs.OnPlayerToggleFlight(new PlayerToggleFlightEvent(this, false)))
                            _flying = false;
                    }
                    break;
                case InputFlagStartCrawling:
                    if (!_crawling)
                    {
                        if (Server?.Events is not { HasPlayerToggleCrawl: true } crawlEvs || crawlEvs.OnPlayerToggleCrawl(new PlayerToggleCrawlEvent(this, true))
                            || !BackToStanding())
                            _crawling = true;
                    }
                    break;
                case InputFlagStopCrawling:
                    if (_crawling)
                    {
                        if (Server?.Events is not { HasPlayerToggleCrawl: true } crawlEvs || crawlEvs.OnPlayerToggleCrawl(new PlayerToggleCrawlEvent(this, false)))
                            _crawling = false;
                    }
                    break;
                case InputFlagStartSprinting: _sprinting = true; break;
                case InputFlagStopSprinting: _sprinting = false; break;
                case InputFlagStartSwimming: _swimming = true; break;
                case InputFlagStopSwimming: _swimming = false; break;
                case InputFlagStartGliding: StartGliding(); break;
                case InputFlagStopGliding: _gliding = false; break;
            }
        if (_server.Events.HasPlayerToggleCrawl && !_crawling && RoomToStand(x, y - EyeHeight, z))
            _stoodAt = (x, y, z);
        if (missedSwing)
        {
            if (Server?.Events is { HasPlayerMissSwing: true } missEvs)
            {
                var missEvent = new PlayerMissSwingEvent(this);
                if (!missEvs.OnPlayerMissSwing(missEvent))
                    missedSwing = false;
            }
            if (missedSwing)
            {
                _server.BroadcastInExcept(World, this, Entities.EntityPackets.Swing(EntityId));
                _server.BroadcastInExcept(World, this, LevelSound("attack.nodamage", Position.X, Position.Y, Position.Z, -1));
                Lunge();
            }
        }
        if (sneaking && !Sneaking && Riding is not null)
            _server.Vehicles.Dismount(this); // sneaking gets off
        if (sneaking != Sneaking)
        {
            if (_server.Events.HasPlayerToggleAction)
            {
                var toggleEv = new PlayerToggleActionEvent(this, ToggleActionType.Sneak, sneaking);
                if (!_server.Events.OnPlayerToggleAction(toggleEv))
                    sneaking = Sneaking;
            }
            Sneaking = sneaking;
            if (Sneaking)
            {
                var ridden = _server.CustomEntities.All.FirstOrDefault(e => e.Rider == this);
                ridden?.Dismount();
            }
        }
        if (IsAfk) SetAfk(false);
        var inputMode = reader.VarUInt32();
        if (inputMode != _inputMode)
        {
            var oldMode = _inputMode;
            _inputMode = inputMode;
            if (Server?.Events is { HasPlayerInputModeChange: true } modeEvs)
                modeEvs.OnPlayerInputModeChange(new PlayerInputModeChangeEvent(this, oldMode, inputMode));
        }
        reader.VarUInt32(); // play mode
        reader.VarInt32(); // interaction model
        reader.Bytes(8); // interact pitch, yaw
        reader.VarUInt64(); // tick
        reader.Bytes(12); // delta
        if (reader.Bool())
        {
            ReadLegacyItemSlots(ref reader);
            SkipInventoryActions(ref reader);
            OnUseItem(ref reader);
        }
        if (reader.Bool())
        {
            // Only after a request: these ran for every movement packet, resending open containers 20 times a second.
            Send([.. Inventory.HandleRequest(ref reader, GameMode, DropFromHand)]);
            RefreshEnchantOptions();
            SyncOpenContainer();
        }
        if (reader.Bool())
        {
            var count = reader.VarUInt32();
            for (var i = 0; i < count; i++)
                OnBlockAction(reader.VarInt32(), reader.VarInt32(), reader.VarInt32(), reader.VarInt32(), reader.VarInt32());
        }
    }

    // Crawling refused by a plugin: the client crawls by itself where there is no room, so the player goes back to where it
    // last stood. False when that is far or filled since (a block fell on it): then it has to crawl.
    private (float X, float Y, float Z)? _stoodAt;

    private bool BackToStanding()
    {
        if (_stoodAt is not { } at || Math.Abs(at.X - Position.X) + Math.Abs(at.Y - Position.Y) + Math.Abs(at.Z - Position.Z) > 4
            || !RoomToStand(at.X, at.Y - EyeHeight, at.Z))
            return false;
        _hasPendingMovement = false;
        Position = at;
        Send(Packets.MovePlayer(EntityId, at.X, at.Y, at.Z, Pitch, Yaw, Yaw, teleport: true, onGround: true));
        return true;
    }

    // Room for a sneaking body (1.5 high): lower than that the client crawls.
    private bool RoomToStand(float x, float feet, float z, World? world = null)
    {
        const double half = 0.29, low = 0.01, high = 1.48;
        for (var by = (int)Math.Floor(feet + low) - 1; by <= (int)Math.Floor(feet + high); by++) // one lower: fences are 1.5 high
        for (var bx = (int)Math.Floor(x - half); bx <= (int)Math.Floor(x + half); bx++)
        for (var bz = (int)Math.Floor(z - half); bz <= (int)Math.Floor(z + half); bz++)
            foreach (var b in Entities.BlockPhysics.Boxes((world ?? World).GetBlock(bx, by, bz)))
                if (bx + b[0] < x + half && bx + b[3] > x - half && by + b[1] < feet + high && by + b[4] > feet + low && bz + b[2] < z + half && bz + b[5] > z - half)
                    return false;
        return true;
    }

    // Dragonfly player.Drop: from 1.4 above the feet, at 0.4 in the look direction, picked up after 2 s.
    private void DropFromHand(ItemStack stack)
    {
        var yaw = Yaw * MathF.PI / 180;
        var pitch = Pitch * MathF.PI / 180;
        var velocity = (-MathF.Sin(yaw) * MathF.Cos(pitch) * 0.4f, -MathF.Sin(pitch) * 0.4f, MathF.Cos(yaw) * MathF.Cos(pitch) * 0.4f);
        _server.DropItem(stack, Position.X, Position.Y - EyeHeight + 1.4f, Position.Z, velocity, pickupDelay: 40, world: World);
    }

    // Player action ids (gophertunnel protocol/player.go).
    private const int InputFlagSneaking = 8, InputFlagStartJumping = 31, InputFlagMissedSwing = 39, InputFlagStartFlying = 42, InputFlagStopFlying = 43, InputFlagStartCrawling = 40, InputFlagStopCrawling = 41,
        InputFlagVerticalCollision = 50, InputFlagStartSprinting = 25, InputFlagStopSprinting = 26, InputFlagStartSwimming = 29,
        InputFlagStopSwimming = 30, InputFlagStartGliding = 32, InputFlagStopGliding = 33; // gophertunnel packet/player_auth_input.go
        private bool _onGround, _flying, _crawling;
    private uint _inputMode;
    private bool _isAfk;

    /// <summary>Whether the player is currently flying.</summary>
    public bool IsFlying => _flying;

    /// <summary>Whether the player is currently crawling.</summary>
    public bool IsCrawling => _crawling;

    /// <summary>The current client input mode.</summary>
    public uint InputMode => _inputMode;

    /// <summary>Whether the player is marked as AFK.</summary>
    public bool IsAfk => _isAfk;

    /// <summary>Sets the AFK state of the player and fires PlayerAfkEvent.</summary>
    public void SetAfk(bool afk)
    {
        if (_isAfk == afk) return;
        if (Server?.Events is { HasPlayerAfk: true } afkEvs)
        {
            var ev = new PlayerAfkEvent(this, afk);
            if (!afkEvs.OnPlayerAfk(ev)) return;
            afk = ev.IsAfk;
        }
        _isAfk = afk;
    }
    private float _headYaw = float.NaN; // NaN until the client sends one: the body yaw is used

    /// <summary>Holding sneak: right clicks place against containers and doors instead of using them.</summary>
    public bool Sneaking { get; private set; }

    private const int StartBreak = 0, AbortBreak = 1, StopBreak = 2, CreativeDestroyBlock = 13, PredictDestroyBlock = 26,
        ContinueDestroyBlock = 27;
    private const int LevelEventStartCracking = 3600, LevelEventStopCracking = 3601, LevelEventBreakSpeed = 3602,
        LevelEventDestroyParticles = 2001, LevelEventPunchBlock = 2014;
    private (int X, int Y, int Z)? _breaking;
    private int _breakFace, _breakFxTicker;
    private float _breakSpeed, _breakProgress; // per tick, as PocketMine's SurvivalBlockBreakHandler

    // As PocketMine (InGamePacketHandler, SurvivalBlockBreakHandler): everyone who sees the block, the breaker included
    // (its client only draws the cracks it is told about), gets the crack speed, once per block: the client also
    // sends "continue" for the block it is already breaking. Releasing the button only stops the cracks; the block
    // breaks on "predict destroy" (or the break transaction).
    private void OnBlockAction(int action, int x, int y, int z, int face)
    {
        _ = face;
        switch (action)
        {
            case StartBreak or ContinueDestroyBlock:
            {
                SwingArm();
                if (_breaking == (x, y, z))
                    return;
                if (_breaking is { } previous) // holding the button onto the next block: the old cracks go
                    _server.BroadcastIn(World, Packets.LevelEvent(LevelEventStopCracking, previous.X, previous.Y, previous.Z, 0));
                _breaking = (x, y, z);
                _breakFace = face;
                _breakFxTicker = 0;
                _breakProgress = 0;
                _breakSpeed = 0;
                if (action == StartBreak && (PutOutFire(x, y, z, face) || PunchMachine(x, y, z, face)))
                    return;
                if (GameMode == GameMode.Creative || World.GetBlock(x, y, z) is not { IsAir: false } block)
                    return;
                _breakSpeed = BreakProgressPerTick(block);
                if (_breakSpeed is > 0 and < 1)
                    _server.BroadcastIn(World, Packets.LevelEvent(LevelEventStartCracking, x, y, z, (int)(65535 * _breakSpeed)));
                break;
            }
            case AbortBreak or StopBreak:
            {
                if (_breaking is not { } cracking)
                    return;
                _breaking = null;
                _server.BroadcastIn(World, Packets.LevelEvent(LevelEventStopCracking, cracking.X, cracking.Y, cracking.Z, 0));
                break;
            }
            case PredictDestroyBlock or CreativeDestroyBlock:
                SwingArm();
                _breaking = null;
                _server.BroadcastIn(World, Packets.LevelEvent(LevelEventStopCracking, x, y, z, 0));
                if (!JustPunched(x, y, z))
                    BreakBlock(x, y, z);
                break;
        }
    }

    // PocketMine Player::attackBlock: punching the face of a block with fire on it puts the fire out.
    private bool PutOutFire(int x, int y, int z, int face)
    {
        if (face is < 0 or > 5)
            return false;
        var (fx, fy, fz) = Side(x, y, z, face);
        if (World.GetBlock(fx, fy, fz)?.Name is not ("minecraft:fire" or "minecraft:soul_fire") || SpawnProtected(fx, fz))
            return false;
        World.SetBlock(fx, fy, fz, Blocks.Air);
        _server.BroadcastIn(World, Packets.UpdateBlock(fx, fy, fz, Blocks.Air.NetworkId));
        _server.BroadcastIn(World, LevelSound("extinguish.fire", fx + 0.5f, fy + 0.5f, fz + 0.5f, -1));
        return true;
    }

    private static (int X, int Y, int Z) Side(int x, int y, int z, int face) => face switch
    {
        0 => (x, y - 1, z),
        1 => (x, y + 1, z),
        2 => (x, y, z - 1),
        3 => (x, y, z + 1),
        4 => (x - 1, y, z),
        5 => (x + 1, y, z),
        _ => throw new InvalidDataException($"Invalid block face {face}."),
    };

    // PocketMine SurvivalBlockBreakHandler::calculateBreakProgressPerTick: 5 times slower in the air (unless flying)
    // and with the head under water (unless aqua affinity), haste and mining fatigue.
    internal float BreakProgressPerTick(BlockType block)
    {
        var ticks = (float)DropRules.BreakTicks(block, Inventory.Held);
        if (ticks <= 0)
            return 1;
        // On the ground: the client's collision flag, or a solid block under the feet (in case the flag is missing).
        if (!_onGround && !_flying && !Entities.BlockPhysics.IsSolid(World.GetBlock((int)MathF.Floor(Position.X),
                (int)MathF.Floor(Position.Y - EyeHeight - 0.05f), (int)MathF.Floor(Position.Z))))
            ticks *= 5;
        if (World.GetBlock((int)MathF.Floor(Position.X), (int)MathF.Floor(Position.Y), (int)MathF.Floor(Position.Z))?.Name.EndsWith("water") == true
            && Enchanting.Level(Inventory.Armour[0], "aqua_affinity") == 0)
            ticks *= 5;
        var progress = 1 / ticks;
        // Conduit Power also digs as Haste does; the stronger of the two counts.
        var haste = Math.Max(_activeEffects.GetValueOrDefault(EffectType.Haste)?.Amplifier ?? -1, _activeEffects.GetValueOrDefault(EffectType.ConduitPower)?.Amplifier ?? -1) + 1;
        if (haste > 0)
            progress *= (1 + 0.2f * haste) * MathF.Pow(1.2f, haste);
        if (_activeEffects.TryGetValue(EffectType.MiningFatigue, out var fatigue))
            progress *= MathF.Pow(0.21f, fatigue.Amplifier + 1);
        return progress;
    }

    // PocketMine SurvivalBlockBreakHandler::update, every tick while breaking: the crack speed follows the player
    // (jumping, swimming, effects) and every 5 ticks the others see the punch particles and the arm, and hear it.
    internal void TickBreaking()
    {
        if (_breaking is not { } at || _breakSpeed <= 0)
            return;
        var block = World.GetBlock(at.X, at.Y, at.Z);
        var dx = at.X + 0.5 - Position.X;
        var dy = at.Y + 0.5 - Position.Y;
        var dz = at.Z + 0.5 - Position.Z;
        if (block is not { IsAir: false } || dx * dx + dy * dy + dz * dz > MaxReach * MaxReach)
        {
            _breaking = null;
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventStopCracking, at.X, at.Y, at.Z, 0));
            return;
        }
        var speed = BreakProgressPerTick(block);
        if (MathF.Abs(speed - _breakSpeed) > 0.0001f)
        {
            _breakSpeed = speed;
            _server.BroadcastIn(World, Packets.LevelEvent(LevelEventBreakSpeed, at.X, at.Y, at.Z, (int)(65535 * speed)));
        }
        _breakProgress += _breakSpeed;
        if (_breakFxTicker++ % 5 != 0 || _breakProgress >= 1)
            return;
        _server.BroadcastInExcept(World, this, Packets.LevelEvent(LevelEventPunchBlock, at.X, at.Y, at.Z, unchecked((int)block.NetworkId) | _breakFace << 24));
        _server.BroadcastInExcept(World, this, LevelSound("hit", at.X + 0.5f, at.Y + 0.5f, at.Z + 0.5f, unchecked((int)block.NetworkId)));
        SwingArm();
    }

    private long _lastSwingAt;

    // The others see the arm, at the pace of a normal swing: one broken block is reported by several actions.
    private void SwingArm()
    {
        var now = Environment.TickCount64;
        if (now - _lastSwingAt < 200)
            return;
        _lastSwingAt = now;
        _server.BroadcastInExcept(World, this, Entities.EntityPackets.Swing(EntityId));
    }

    // LevelSoundEvent: name, position, extra data, entity type, baby, global, actor id, ...
    internal static byte[] LevelSound(string name, float x, float y, float z, int data) =>
        new BedrockWriter().VarUInt32(123).String(name).Vec3(x, y, z).VarInt32(data)
            .String("").Bool(false).Bool(false).Int64(-1).Bool(false).ToArray();

    // PocketMine InGamePacketHandler::syncBlocksNearby: after a refused action the client may have predicted more
    // than one block (the other half of a door, a placed block's neighbours), so the block and its sides are resent.
    private void ResyncAround(int x, int y, int z)
    {
        for (var face = -1; face < 6; face++)
        {
            var (bx, by, bz) = face < 0 ? (x, y, z) : Side(x, y, z, face);
            if (World.GetBlock(bx, by, bz) is not { } block)
                continue;
            Send(Packets.UpdateBlock(bx, by, bz, block.NetworkId),
                Packets.UpdateBlock(bx, by, bz, World.IsWaterlogged(bx, by, bz) ? Fluids.Source("water").NetworkId : Blocks.Air.NetworkId, layer: 1));
            if (World.GetBlockEntity(bx, by, bz) is { Hidden: false } entity)
                Send(BlockEntity.DataPacket(bx, by, bz, entity)); // a sign keeps its text
        }
    }

    // LegacyRequestId and the optional legacy set-item-slots list.
    private static void ReadLegacyItemSlots(ref BedrockReader reader)
    {
        reader.VarInt32();
        if (!reader.Bool())
            return;
        var count = reader.VarUInt32();
        for (var i = 0; i < count; i++)
        {
            reader.Byte();
            reader.ByteArray();
        }
    }

    // InventoryAction: source type, optional window id, optional source flags, slot, old item, new item.
    private static void SkipInventoryActions(ref BedrockReader reader)
    {
        var count = reader.VarUInt32();
        for (var i = 0; i < count; i++)
        {
            reader.VarUInt32();
            if (reader.Bool())
                reader.Byte();
            if (reader.Bool())
                reader.VarUInt32();
            reader.VarUInt32();
            SkipItemInstance(ref reader);
            SkipItemInstance(ref reader);
        }
    }

    // LegacyRequestId, [legacy slots], type, actions, then the use-item data.
    private void OnInventoryTransaction(ref BedrockReader reader)
    {
        ReadLegacyItemSlots(ref reader);
        const uint useItem = 2, useItemOnEntity = 3;
        var type = reader.VarUInt32();
        if (type == 0) // normal: how the client drops items with the drop key (Q)
        {
            OnDropTransaction(ref reader);
            return;
        }
        if (type == 4) // release item: stopped eating, or a drawn bow, crossbow, trident or spear is let go
        {
            _eatingSince = -1;
            OnReleaseItem();
        }
        if (type is not (useItem or useItemOnEntity))
            return; // ponytail: normal, mismatch and release transactions are not used
        SkipInventoryActions(ref reader);
        if (type == useItem)
            OnUseItem(ref reader);
        else
            OnUseItemOnEntity(ref reader);
    }

    // UseItemTransactionData: action, trigger, block position, face, hotbar slot, hand, held item, ...
    private void OnUseItem(ref BedrockReader reader)
    {
        // The move of this same packet first (PocketMine handles movement at once): placing a block under yourself
        // while jumping was refused because the server still saw you standing there.
        ApplyPendingMovementNow();
        const int clickBlock = 0, clickAir = 1, breakBlock = 2;
        var action = reader.VarInt32();
        reader.Byte(); // trigger type
        var bx = reader.VarInt32();
        var by = reader.VarInt32();
        var bz = reader.VarInt32();
        var face = reader.Byte();
        reader.VarInt32(); // hotbar slot
        reader.Byte(); // hand
        // Held item: id, count, meta, [stack net id], block runtime id, user data.
        var heldId = BinaryPrimitivesReadInt16(ref reader);
        reader.Bytes(2);
        reader.VarUInt32();
        if (reader.Bool())
            reader.VarInt32();
        var heldBlock = Blocks.ByNetworkId(reader.VarUInt32());
        reader.ByteArray();
        var clickY = 0f;
        _clickedAt = (0.5f, 0.5f, 0.5f);
        if (reader.Remaining > 0) // the short form used by tests stops after the held item
        {
            var positions = reader.Bytes(24); // player position, clicked position (x, y, z)
            clickY = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(positions[16..]);
            _clickedAt = (System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(positions[12..]), clickY,
                System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(positions[20..]));
            reader.VarUInt32(); // clicked block runtime id
            var predicted = reader.Bytes(2)[0] == 1; // client prediction, cooldown state
            // PocketMine's "client spam bug" filter: holding right click on a block resends the very same click
            // (same block, face, player and click positions) within 100 ms; acting on it toggled doors twice.
            if (action == clickBlock)
            {
                var now = Environment.TickCount64;
                var spam = now - _lastClickAt < 100 && _lastClick == (bx, by, bz, face) && positions.SequenceEqual(_lastClickPositions);
                _lastClickAt = now;
                _lastClick = (bx, by, bz, face);
                positions.CopyTo(_lastClickPositions);
                if (spam)
                    return;
                if (predicted) // the client placed or used something, so it moved its own arm
                    SwingArm();
            }
        }

        if (action is clickBlock or clickAir && ScreenOpening)
        {
            if (action == clickBlock) // the client may have placed the held block already
            {
                var (sx, sy, sz) = Side(bx, by, bz, face);
                foreach (var (x, y, z) in new[] { (bx, by, bz), (sx, sy, sz) })
                    if (World.GetBlock(x, y, z) is { } real)
                        Send(Packets.UpdateBlock(x, y, z, real.NetworkId));
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, Inventory.Held));
            }
            return;
        }
        if (action == clickAir)
        {
            UseItemInAir();
            return;
        }
        if (action == breakBlock)
        {
            SwingArm();
            BreakBlock(bx, by, bz);
            return;
        }
        // Using the clicked block (doors, containers, tables...) unless sneaking, then using the held item on it.
        if (action == clickBlock && World.GetBlock(bx, by, bz) is { } clicked)
        {
            if (!Sneaking && UseBlock(clicked, bx, by, bz, face))
                return;
            if (Inventory.Held is { } used && !_server.Events.OnItemUse(new ItemUseEvent(this, used, bx, by, bz, clicked, face)))
            {
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, used));
                return;
            }
            if (Inventory.Held is { } tool && UseItemOn(tool, clicked, bx, by, bz, face))
                return;
        }
        if (action == clickBlock && Inventory.Held is { } egg && egg.Type.Name.EndsWith("_spawn_egg"))
        {
            UseSpawnEgg(egg, bx, by, bz, face);
            return;
        }
        heldBlock ??= PlacedBlock(Inventory.Held); // beds, doors, signs... are items that place a block of their own
        if (action != clickBlock || heldId == 0 || heldBlock is null || heldBlock.IsAir)
            return; // not placing a block: interaction only
        // Clicking a replaceable block (tall grass, a thin snow layer...) puts the new block in its place, as the client
        // predicts it: placing next to it left a second, ghost block on the client.
        if (TryMergeSlab(bx, by, bz, face, heldBlock) || TryStack(bx, by, bz, face, heldBlock))
            return;
        var (px, py, pz) = World.GetBlock(bx, by, bz) is { IsAir: false } target && IsReplaceable(target)
            && !(heldBlock.Name == "minecraft:waterlily" && target.Name.EndsWith("water")) ? (bx, by, bz) : Side(bx, by, bz, face);
        PlaceBlock(px, py, pz, heldBlock, face, clickY - MathF.Floor(clickY));
    }

    private long _lastClickAt;
    private (int, int, int, byte) _lastClick;
    private readonly byte[] _lastClickPositions = new byte[24];

    private static short BinaryPrimitivesReadInt16(ref BedrockReader reader) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(reader.Bytes(2));

    // ItemInstance: id, count, meta, [stack network id], block runtime id, length-prefixed user data.
    private static void SkipItemInstance(ref BedrockReader reader)
    {
        reader.Bytes(4); // id, count
        reader.VarUInt32();
        if (reader.Bool())
            reader.VarInt32();
        reader.VarUInt32();
        reader.ByteArray();
    }

    /// <summary>Items, armour and off-hand of this player (server-authoritative).</summary>
    public PlayerInventory Inventory { get; } = new();

    private bool _inventoryOpen;
    private long _inventoryOpenedAt;
    private readonly HashSet<uint> _ignoredPackets = [];

    /// <summary>What to save for this player.</summary>
    public PlayerData Snapshot()
    {
        // Left on the death screen: it comes back where it would have respawned, not beside its things.
        var (world, x, y, z) = Dead ? HomeSpawn() : (World, Position.X, Position.Y - EyeHeight, Position.Z);
        return new(x, y, z, GameMode, Inventory.SelectedSlot,
        PlayerData.Save(Inventory.Main), PlayerData.Save(Inventory.Armour), PlayerData.Save(Inventory.Offhand), ExperienceLevel, ExperienceProgress, PlayerData.Save(Inventory.EnderChest), world.Dimension, HideArmour, _server.NameOf(world));
    }

    // Blocks a placed block replaces (Dragonfly block/*.go ReplaceableBy).
    private static readonly HashSet<string> Replaceable =
    [
        "minecraft:air", "minecraft:water", "minecraft:flowing_water", "minecraft:lava", "minecraft:flowing_lava",
        "minecraft:short_grass", "minecraft:tall_grass", "minecraft:fern", "minecraft:large_fern", "minecraft:deadbush",
        "minecraft:seagrass", "minecraft:vine", "minecraft:glow_lichen", "minecraft:fire", "minecraft:snow_layer", "minecraft:bubble_column",
    ];

    // A snow layer is only replaced while it is one layer thick (Dragonfly block/snow.go).
    private static bool IsReplaceable(BlockType? block) => block is not null && Replaceable.Contains(block.Name)
        && (block.Name != "minecraft:snow_layer" || Convert.ToInt32(block.States.GetValueOrDefault("height", 0)) == 0);

    /// <summary>The player's current game mode (changed with the gamemode command).</summary>
    public GameMode GameMode { get; private set; }

    public void SetGameMode(GameMode mode)
    {
        if (GameMode == mode) return;
        if (Server?.Events is { HasPlayerGameModeChange: true } gmEvs)
        {
            var ev = new PlayerGameModeChangeEvent(this, mode);
            if (!gmEvs.OnPlayerGameModeChange(ev)) return;
            mode = ev.NewGameMode;
        }
        var previous = GameMode;
        GameMode = mode;
        Send(Packets.SetPlayerGameType((int)mode));
        if (_canFly || _god || mode == GameMode.Spectator || previous == GameMode.Spectator)
            SendAbilities(); // flying / god mode / spectator flight and no-clip
    }

    private void PlaceBlock(int x, int y, int z, BlockType block, int face = 1, float clickY = 0)
    {
        // Moves are applied once a tick: a player who has just turned would place the block as they looked before.
        var (yaw, pitch) = _hasPendingMovement ? (_pendingYaw, _pendingPitch) : (Yaw, Pitch);
        var world = World;
        var current = world.GetBlock(x, y, z);
        var dx = x + 0.5 - Position.X;
        var dy = y + 0.5 - (Position.Y - EyeHeight / 2);
        var dz = z + 0.5 - Position.Z;
        var held = Inventory.Held;
        var survival = GameMode != GameMode.Creative;
        if (current is null || SpawnProtected(x, z) || !IsReplaceable(current) || dx * dx + dy * dy + dz * dz > MaxReach * MaxReach
            || y is < Chunk.MinY or > Chunk.MaxY
            || survival && PlacedBlock(held)?.Name != block.Name
            || !_server.Events.OnPlace(new BlockEvent(this, x, y, z, block))) // survival: the block must really be in hand
        {
            ResyncAround(x, y, z);
            if (survival)
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, held));
            return;
        }
        var parts = BlockPlacement.Place(block, x, y, z, face, clickY, yaw, pitch,
            (fx, fy, fz) => IsReplaceable(world.GetBlock(fx, fy, fz)) && !SpawnProtected(fx, fz));
        if (parts.Count > 0 && VanillaPlacement.Orient(parts[0].Block, world.GetBlock, x, y, z, face, yaw, pitch, Sneaking) is { } turned)
            parts[0] = (x, y, z, turned);
        else
            parts.Clear(); // nothing holds it there
        // Like Dragonfly, a solid block cannot go where a player stands (no room for the door top either).
        if (parts.Count == 0 || parts.Any(p => Entities.BlockPhysics.IsSolid(p.Block) && OccupiedByPlayer(p.X, p.Y, p.Z)))
        {
            ResyncAround(x, y, z); // undo the client's prediction
            if (survival)
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, held));
            return;
        }
        foreach (var (px, py, pz, part) in parts)
        {
            world.SetBlock(px, py, pz, part);
            _server.BroadcastIn(World, Packets.UpdateBlock(px, py, pz, part.NetworkId));
            if (BlockEntity.For(part) is { } entity)
            {
                if (entity.Id == "Bed" && held is not null)
                    entity.Colour = (byte)held.Meta;
                if (entity.Id == "Banner" && held is not null)
                {
                    entity.Data["Base"] = (int)held.Meta;
                    if (held.Nbt?.GetValueOrDefault("Patterns") is { } patterns)
                        entity.Data["Patterns"] = patterns;
                }
                if (entity.Id == "Skull")
                    entity.Data["Rotation"] = (float)(Math.Round((yaw + 180) / 22.5) * 22.5 % 360); // it looks at the player
                if (entity.Id == "ShulkerBox" && held is not null)
                {
                    _server.PlaceShulker(world, px, py, pz, held, (byte)face);
                    continue;
                }
                if (entity.Id == "DecoratedPot" && held?.Nbt?.GetValueOrDefault("sherds") is NbtList { ElementType: 8, Values.Count: 4 } sherds)
                    entity.Data["sherds"] = sherds;
                world.SetBlockEntity(px, py, pz, entity);
                if (!entity.Hidden)
                    _server.BroadcastIn(World, BlockEntity.DataPacket(px, py, pz, entity));
                if (entity.Id == "Chest")
                    world.PairChest(px, py, pz);
                if (entity.Id is "Sign" or "HangingSign")
                    EditSign(px, py, pz, front: true);
            }
        }
        if (Fluids.IsSource(current) && current.Name.EndsWith("water") && Fluids.Waterloggable(parts[0].Block))
            _server.SetWaterlogged(world, x, y, z, true);
        _server.BroadcastInExcept(World, this, LevelSound("place", x + 0.5f, y + 0.5f, z + 0.5f, unchecked((int)parts[0].Block.NetworkId)));
        _server.ApplyGravity(x, y, z, World);
        World.Fluids.Wake(x, y, z);
        foreach (var (px, py, pz, _) in parts)
        {
            _server.UpdateShapes(px, py, pz, World);
            _server.CheckNeighbours(px, py, pz, World);
            _server.NeighboursChanged(World, px, py, pz);
        }
        _server.Vibrate(World, x, y, z, 13, "block_place", this);
        if (Rails.IsRail(block))
            Rails.Connect(World, x, y, z, (rx, ry, rz, shaped) => _server.SetBlockAndUpdate(rx, ry, rz, shaped, World));
        if (survival)
            Send(Inventory.ConsumeHeld());
        if (block.Name == "minecraft:wither_skeleton_skull")
            _server.TryBuildWither(world, x, y, z);
        if (block.Name is "minecraft:carved_pumpkin" or "minecraft:lit_pumpkin")
            _server.TryBuildGolem(world, x, y, z);
    }

    // True when a player's box (0.6 wide, 1.8 high from the feet) overlaps the block at (x, y, z).
    // ponytail: mobs are not checked yet; they get pushed out by their own physics.
    private bool OccupiedByPlayer(int x, int y, int z) => _server.Players.Any(p =>
    {
        if (!p.IsInGame)
            return false;
        var (px, eyes, pz) = p.Position;
        var feet = eyes - EyeHeight;
        // A small margin like PocketMine's bounding boxes: standing on the block or brushing its side does not count.
        const double e = 0.05;
        return px + 0.3 - e > x && px - 0.3 + e < x + 1 && pz + 0.3 - e > z && pz - 0.3 + e < z + 1 && feet + 1.8 - e > y && feet + e < y + 1;
    });

    private void BreakBlock(int x, int y, int z)
    {
        var world = World;
        var current = world.GetBlock(x, y, z);
        var dx = x + 0.5 - Position.X;
        var dy = y + 0.5 - (Position.Y - EyeHeight / 2);
        var dz = z + 0.5 - Position.Z;
        var allowed = current is not null && !current.IsAir && dx * dx + dy * dy + dz * dz <= MaxReach * MaxReach
                      && (!current.Unbreakable || GameMode == GameMode.Creative) && !SpawnProtected(x, z);
        // Like PocketMine's BlockBreakEvent, plugins see (and may change) the drops and the experience.
        var breakEvent = new BlockEvent(this, x, y, z, current!);
        if (allowed && GameMode == GameMode.Survival)
            (breakEvent.Drops, breakEvent.Xp) = BreakDrops(current!);
        // Shulker boxes keep their contents (even broken in creative), banners their patterns.
        var broken = world.GetBlockEntity(x, y, z);
        if (allowed && broken is { Id: "ShulkerBox" or "Banner" })
        {
            var item = ItemStack.Of(broken.Id == "Banner" ? "banner" : current!.Name) is { } bare ? broken.OnItem(bare) : null;
            if (item is not null && (GameMode == GameMode.Survival || broken.Id == "ShulkerBox" && item.Nbt is not null))
                breakEvent.Drops = [item];
        }
        allowed = allowed && _server.Events.OnBreak(breakEvent);
        if (!allowed)
        {
            ResyncAround(x, y, z); // undo the client's prediction
            return;
        }
        if (current!.Name == "minecraft:dragon_egg" && GameMode != GameMode.Creative && _server.TeleportDragonEgg(world, x, y, z))
        {
            ResyncAround(x, y, z); // punched, it goes away instead of breaking
            return;
        }
        // Containers spill their contents (in every game mode, like vanilla) and close for their viewers.
        if (broken is { Items: { } contents, Id: not "ShulkerBox" })
        {
            _server.CloseContainerFor((x, y, z), World);
            for (var slot = 0; slot < contents.Size; slot++)
                if (contents[slot] is { } stack)
                {
                    _server.DropItem(stack, x + 0.5f, y + 0.5f, z + 0.5f, world: World);
                    contents[slot] = null;
                }
        }
        if (current!.Name == "minecraft:trip_wire" && DropRules.IsTool(Inventory.Held?.Type.Name, "shears"))
            world.SetBlock(x, y, z, With(current, "disarmed_bit", (byte)1)); // cut with shears: the hooks do not go off
        world.SetBlock(x, y, z, Blocks.Air);
        _server.LeafSupportChanged(world, x, y, z, current!, Blocks.Air);
        AddExhaustion(0.005f);
        World.Fluids.Wake(x, y, z);
        _server.BroadcastIn(World, Packets.UpdateBlock(x, y, z, Blocks.Air.NetworkId));
        // Doors, beds and tall plants: the other half goes too (without a second drop).
        if (BlockPlacement.OtherHalf(current!, x, y, z) is { } other && world.GetBlock(other.X, other.Y, other.Z)?.Name == current!.Name)
        {
            world.SetBlock(other.X, other.Y, other.Z, Blocks.Air);
            _server.BroadcastIn(World, Packets.UpdateBlock(other.X, other.Y, other.Z, Blocks.Air.NetworkId));
        }
        if (StrawHalf(current!, x, y, z) is var (strawX, strawY, strawZ))
        {
            world.SetBlock(strawX, strawY, strawZ, Blocks.Air);
            _server.BroadcastIn(World, Packets.UpdateBlock(strawX, strawY, strawZ, Blocks.Air.NetworkId));
        }
        _server.ApplyGravity(x, y + 1, z, World);
        _server.UpdateShapes(x, y, z, World);
        _server.CheckSupport(x, y + 1, z, World); // what stood on it falls (sugar cane, flowers, torches...)
        _server.AfterBreak(this, world, x, y, z, current!);
        if (current!.Name is "minecraft:obsidian" or "minecraft:portal")
            BreakPortal(x, y, z);
        // The breaker included: its client shows no particles of its own, in survival either (seen on 1.26.71).
        _server.BroadcastIn(World, Packets.LevelEvent(LevelEventDestroyParticles, x, y, z, unchecked((int)current!.NetworkId)));
        if (GameMode == GameMode.Creative) // nor the sound of an instant break
            Send(LevelSound("break", x + 0.5f, y + 0.5f, z + 0.5f, unchecked((int)current.NetworkId)));
        if (GameMode != GameMode.Survival)
        {
            if (broken?.Id == "ShulkerBox")
                foreach (var drop in breakEvent.Drops)
                    _server.DropItem(drop, x + 0.5f, y + 0.25f, z + 0.5f, world: World);
            return;
        }
        // Tools wear out on blocks that are not broken instantly (swords twice as fast).
        if (DropRules.HardnessOf(current) > 0)
            WearHeld(DropRules.IsTool(Inventory.Held?.Type.Name, "sword") ? 2 : 1);
        if (breakEvent.Xp > 0)
            _server.DropExperience(breakEvent.Xp, x + 0.5, y + 0.5, z + 0.5, World);
        foreach (var drop in breakEvent.Drops)
            _server.DropItem(drop, x + 0.5f, y + 0.25f, z + 0.5f, world: World);
    }

    // What breaking this block with the held item gives: items and experience.
    private (List<ItemStack> Drops, int Xp) BreakDrops(BlockType current)
    {
        var held = Inventory.Held;
        var drops = DropRules.Drops(current, held, Random.Shared); // Silk Touch and Fortune included
        if (current.Name == "minecraft:mob_spawner" && DropRules.CanHarvest("mob_spawner", held))
            return (drops, Random.Shared.Next(15, 44)); // no item, only experience
        return (drops, (drops.Count > 0 || current.Name.Contains("sculk")) && Enchanting.Level(held, "silk_touch") == 0 ? BlockExperience(current.Name) : 0);
    }

    /// <summary>
    /// The movement of this tick applied (events, chunks); the packet the others must see is returned instead of
    /// being sent, so the server hands it to the viewers in parallel.
    /// </summary>
    internal byte[]? FlushTickMovement()
    {
        if (!_hasPendingMovement || _stage == Stage.Closed)
            return null;
        _hasPendingMovement = false;
        _flushingMovement = true;
        try
        {
            ApplyMovement(_pendingPitch, _pendingYaw, _pendingX, _pendingY, _pendingZ);
        }
        finally
        {
            _flushingMovement = false;
        }
        var packet = _moveBroadcast;
        _moveBroadcast = null;
        return packet;
    }

    // The movement of this same packet applied at once (placing, attacking), and shown to the others now.
    private void ApplyPendingMovementNow()
    {
        if (FlushTickMovement() is { } packet)
            _server.BroadcastInChunkExcept(World, ChunkPosition.X, ChunkPosition.Z, this, packet);
    }

    private bool _flushingMovement;
    private byte[]? _moveBroadcast;

    /// <summary>The chunks sent to this player (keys of <see cref="World.ChunkKey"/>): what it sees.</summary>
    internal IReadOnlyCollection<long> SentChunks => _sentChunks;

    private void ApplyMovement(float pitch, float yaw, float x, float y, float z)
    {
        if (_portalCooldown > 0 && !_arrived && Math.Abs(x - Position.X) + Math.Abs(y - Position.Y) + Math.Abs(z - Position.Z) > 8)
            return;
        if (Frozen && Math.Abs(x - Position.X) + Math.Abs(z - Position.Z) + Math.Abs(y - Position.Y) > 0.5)
        {
            Teleport(Position.X, Position.Y - EyeHeight, Position.Z);
            return;
        }
        var moved = Math.Abs(x - Position.X) + Math.Abs(y - Position.Y) + Math.Abs(z - Position.Z) > 0.001
                    || Math.Abs(pitch - Pitch) + Math.Abs(yaw - Yaw) > 0.1;
        if (moved)
        {
            var from = new System.Numerics.Vector3(Position.X, Position.Y, Position.Z);
            var to = new System.Numerics.Vector3(x, y, z);
            var isBlockChange = (int)Math.Floor(from.X) != (int)Math.Floor(to.X)
                || (int)Math.Floor(from.Y) != (int)Math.Floor(to.Y)
                || (int)Math.Floor(from.Z) != (int)Math.Floor(to.Z);

            if (_server.Events.HasPlayerMove)
            {
                var ev = new PlayerMoveEvent(this, from, to, yaw, pitch, isBlockChange);
                if (!_server.Events.OnMove(ev))
                {
                    Send(Packets.MovePlayer(EntityId, from.X, from.Y, from.Z, Pitch, Yaw, Yaw, teleport: true, onGround: true));
                    return;
                }
                if (ev.To != to)
                {
                    x = ev.To.X;
                    y = ev.To.Y;
                    z = ev.To.Z;
                    Send(Packets.MovePlayer(EntityId, x, y, z, pitch, yaw, yaw, teleport: true, onGround: true));
                }
            }

            Position = (x, y, z);
            Pitch = pitch;
            Yaw = yaw;
            UpdateChunks(ChunkPosition.X, ChunkPosition.Z);
            // Only to the players who see this chunk (they get the position again when the chunk is sent to them),
            // with the real head turn and ground state: walking and landing animate as vanilla.
            var (cx, cz) = ChunkPosition;
            if (_flushingMovement)
                _moveBroadcast = MovePacket(teleport: false); // sent by the server to the viewers, on all cores
            else
                _server.BroadcastInChunkExcept(World, cx, cz, this, MovePacket(teleport: false));
        }
    }

    private byte[] MovePacket(bool teleport) => Packets.MovePlayer(EntityId, Position.X, Position.Y, Position.Z, Pitch, Yaw,
        float.IsNaN(_headYaw) ? Yaw : _headYaw, teleport, _onGround);

    internal void UpdateChunks(int centerX, int centerZ)
    {
        if (_viewRadius == 0 || _centerChunk == (centerX, centerZ))
            return;
        var oldChunk = _centerChunk;
        _centerChunk = (centerX, centerZ);
        if (oldChunk != (int.MinValue, int.MinValue) && Server?.Events is { HasPlayerChunkEnter: true } chunkEvs)
            chunkEvs.OnPlayerChunkEnter(new PlayerChunkEnterEvent(this, centerX, centerZ, oldChunk.X, oldChunk.Z));
        var keep = (_viewRadius + 1) * (_viewRadius + 1);

        List<long>? toRemove = null;
        foreach (var key in _sentChunks)
        {
            var (cx, cz) = World.UnpackChunkKey(key);
            if (Distance2(cx - centerX, cz - centerZ) > keep)
            {
                toRemove ??= [];
                toRemove.Add(key);
                if (World.LoadedChunk(cx, cz) is { } chunk)
                    chunk.Viewers.Remove(this);
            }
        }
        if (toRemove is not null)
        {
            for (var i = 0; i < toRemove.Count; i++)
                _sentChunks.Remove(toRemove[i]);
        }

        List<long>? reqToRemove = null;
        foreach (var key in _requestedChunks)
        {
            var (cx, cz) = World.UnpackChunkKey(key);
            if (Distance2(cx - centerX, cz - centerZ) > keep)
            {
                reqToRemove ??= [];
                reqToRemove.Add(key);
            }
        }
        if (reqToRemove is not null)
        {
            for (var i = 0; i < reqToRemove.Count; i++)
                _requestedChunks.Remove(reqToRemove[i]);
        }

        Send(Packets.NetworkChunkPublisherUpdate((int)Position.X, (int)Position.Y, (int)Position.Z, (uint)_viewRadius * 16));
        var wanted = new List<(int X, int Z, int Dist2)>();
        for (var dx = -_viewRadius; dx <= _viewRadius; dx++)
        for (var dz = -_viewRadius; dz <= _viewRadius; dz++)
        {
            var d2 = Distance2(dx, dz);
            if (d2 <= _viewRadius * _viewRadius)
                wanted.Add((centerX + dx, centerZ + dz, d2));
        }
        wanted.Sort((a, b) => a.Dist2.CompareTo(b.Dist2));

        foreach (var item in wanted)
        {
            var key = World.ChunkKey(item.X, item.Z);
            if (_sentChunks.Contains(key) || !_requestedChunks.Add(key))
                continue;
            var world = World;
            var task = world.GetChunkAsync(item.X, item.Z);
            if (task.IsCompletedSuccessfully)
                OnChunkReady(task, world); // already in memory (spawn, other players): sent now, not a tick later
            else
                task.ContinueWith(t => _server.RunOnMainThread(() => OnChunkReady(t, world)), TaskScheduler.Default);
        }
        TrySpawn();
    }

    private void OnChunkReady(Task<Chunk> task, World world)
    {
        if (_stage == Stage.Closed || world != World)
            return;
        if (!task.IsCompletedSuccessfully)
        {
            _server.Logger.Error($"Chunk generation failed: {task.Exception?.GetBaseException()}");
            return;
        }
        _readyChunks.Add((task.Result, world)); // sent by SendQueuedChunks, a few a tick
    }

    // Chunks ready to go. All of them at once (hundreds when joining) crashed the client: like PocketMine
    // (chunk-sending.per-tick), a few a tick, nearest first.
    private readonly List<(Chunk Chunk, World World)> _readyChunks = [];
    private const int ChunksPerTick = 8;

    /// <summary>Every tick: sends the nearest ready chunks, <see cref="ChunksPerTick"/> at most.</summary>
    internal void SendQueuedChunks()
    {
        if (_readyChunks.Count == 0 || _stage == Stage.Closed)
            return;
        var (px, pz) = ChunkPosition;
        _readyChunks.Sort((a, b) => Distance2(a.Chunk.X - px, a.Chunk.Z - pz).CompareTo(Distance2(b.Chunk.X - px, b.Chunk.Z - pz)));
        var count = Math.Min(ChunksPerTick, _readyChunks.Count);
        var batch = _readyChunks.GetRange(0, count);
        _readyChunks.RemoveRange(0, count);
        foreach (var (chunk, world) in batch)
            if (world == World)
                SendChunk(chunk, world);
    }

    private void SendChunk(Chunk chunk, World world)
    {
        var key = World.ChunkKey(chunk.X, chunk.Z);
        if (!_requestedChunks.Remove(key))
            return; // out of sight meanwhile
        _sentChunks.Add(key);
        chunk.Viewers.Add(this);
        if (_server.Events.HasDataPacketSend) // plugins see, and may change, the packet itself
        {
            var (count, payload) = chunk.NetworkPayload(world.Dimension == 1);
            Send(Packets.LevelChunk(chunk.X, chunk.Z, count, payload, world.Dimension));
        }
        else if (_stage == Stage.InGame && _server.IsTicking)
            _pendingBatches.Add((_pendingOutgoing.Count, chunk.NetworkBatch(world.Dimension)));
        else
            _transport.Send(chunk.NetworkBatch(world.Dimension));
        // Players standing in this chunk: their movements were not sent while it was out of sight.
        foreach (var other in _server.PlayersStandingIn(world, chunk.X, chunk.Z))
            if (other != this && other.IsInGame && other.World == world && other.ChunkPosition == (chunk.X, chunk.Z))
                Send(other.MovePacket(teleport: true));
        TrySpawn();
    }

    private void TrySpawn()
    {
        if (_stage != Stage.ChunkRadius)
            return;
        var (cx, cz) = ChunkPosition;
        for (var dx = -1; dx <= 1; dx++)
        for (var dz = -1; dz <= 1; dz++)
            if (!_sentChunks.Contains(World.ChunkKey(cx + dx, cz + dz)))
                return;
        _stage = Stage.Spawning;
        Send(Packets.PlayStatus(PlayStatus.PlayerSpawn), Items.CreativeContentPacket, Recipes.CraftingDataPacket, Recipes.TrimDataPacket, Packets.SetTime((int)(_server.Overworld(World).Time % int.MaxValue)),
            PlayerPackets.SetPlayerData(EntityId, Name), PlayerPackets.PlayerAttributes(EntityId, Health, Food, Saturation, ExperienceLevel, ExperienceProgress));
        Send([.. Inventory.ContentPackets()]);
        SendCommands();
        if (IsFake) // nobody to answer that the world is loaded
            _server.RunOnMainThread(() => Handle(InitialisedPacket));
    }

    private static int Distance2(int dx, int dz) => dx * dx + dz * dz;

    // bool needsTranslation, u8 category, u8 type, [source], message, xuid, platform id, optional filtered.
    private void OnText(ref BedrockReader reader)
    {
        reader.Bool();
        reader.Byte();
        if ((TextType)reader.Byte() != TextType.Chat)
            return;
        reader.String(); // claimed source name: ignored, the server knows who is talking
        var message = reader.String().Trim();
        if (message.Length is 0 or > 512)
            return;
        var chat = new PlayerChatEvent(this, message);
        if (_server.Events.OnChat(chat))
        {
            var senderName = Prefix.Length > 0 ? $"{Prefix}{Name}§r" : Name;
            _server.Broadcast(Packets.Text(TextType.Chat, chat.Message, senderName), $"<{senderName}> {chat.Message}");
        }
    }

    internal BatchCodec Codec => _codec;

    internal void SendRawBatch(byte[] framedBatch, bool preferUnreliable = false)
    {
        if (_stage == Stage.Closed)
            return;
        FlushOutgoing();
        _transport.Send(framedBatch, preferUnreliable);
    }

    internal void FlushOutgoing()
    {
        // The buffer belongs to the tick thread; outside a tick it is already empty.
        if (!_server.IsTicking || (_pendingOutgoing.Count == 0 && _pendingBatches.Count == 0) || _stage == Stage.Closed)
            return;

        try
        {
            var sent = 0;
            foreach (var (before, batch) in _pendingBatches) // the order of the packets is kept
            {
                SendPending(sent, before);
                sent = before;
                _transport.Send(batch);
            }
            SendPending(sent, _pendingOutgoing.Count);
        }
        finally
        {
            _pendingOutgoing.Clear();
            _pendingBatches.Clear();
        }
    }

    private void SendPending(int start, int end)
    {
        // At most MaxPacketsPerBatch per batch: the proxy (and PocketMine) refuse bigger ones and drop the player
        // (a tick sending many chunks or blocks went over).
        for (; start < end; start += BatchCodec.MaxPacketsPerBatch)
        {
            var count = Math.Min(BatchCodec.MaxPacketsPerBatch, end - start);
            _transport.Send(_codec.EncodeBatch(count == _pendingOutgoing.Count ? _pendingOutgoing : _pendingOutgoing.GetRange(start, count)));
        }
    }

    internal void Send(byte[] packet)
    {
        if (_stage == Stage.Closed)
            return;

        if (Server?.Events is { HasDataPacketSend: true } sendEvents)
        {
            var reader = new BedrockReader(packet.AsSpan());
            var packetId = reader.VarUInt32() & 0x3FF;
            var sendEvent = new DataPacketSendEvent(this, packetId, packet);
            if (!sendEvents.OnDataPacketSend(sendEvent))
                return;
            packet = sendEvent.Packet;
        }

        if (_transport is FakeTransport fake)
        {
            fake.Receive(packet);
            return;
        }

        if (_stage == Stage.InGame && _server.IsTicking)
        {
            _pendingOutgoing.Add(packet);
            return;
        }

        _transport.Send(_codec.Encode(packet));
    }

    internal void Send(params byte[][] packets)
    {
        if (_stage == Stage.Closed || packets.Length == 0)
            return;

        if (_transport is FakeTransport fake)
        {
            foreach (var packet in packets)
                fake.Receive(packet);
            return;
        }

        if (_stage == Stage.InGame && _server.IsTicking)
        {
            _pendingOutgoing.AddRange(packets);
            return;
        }

        if (packets.Length == 1)
            _transport.Send(_codec.Encode(packets[0]));
        else
            foreach (var part in packets.Chunk(BatchCodec.MaxPacketsPerBatch))
                _transport.Send(_codec.Encode(part));
    }

    /// <summary>A right click in the air, or on an entity the item does nothing to: throws, eats, draws the bow...</summary>
    internal void UseItemInAir()
    {
        if (Inventory.Held is { } inHand && _server.Events.HasPlayerItemUse
            && !_server.Events.OnPlayerItemUse(new PlayerItemUseEvent(this, inHand)))
        {
            Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, Inventory.Held));
            return;
        }
        if (UseHeldInAir() || EmptyBundle())
            return;
        if (Entities.ProjectileManager.IsThrowable(Inventory.Held))
        {
            var held = Inventory.Held!;
            if (_server.Projectiles.Launch(this, held.Type.Name, potion: held.Type.Name is Entities.ProjectileManager.SplashPotion or Entities.ProjectileManager.LingeringPotion ? held.Meta : (short)0) is not null
                && GameMode != GameMode.Creative)
                Send(Inventory.ConsumeHeld());
            else
                Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, Inventory.Held));
            return;
        }
        if (Inventory.Held?.Type.Name == "minecraft:bow")
        {
            _bowDrawnSince = _server.CurrentTick;
            return;
        }
        if (!TryEquipHeld()) // right click with armour in hand: the client already shows it worn
            StartEating();
        return;
    }
}



