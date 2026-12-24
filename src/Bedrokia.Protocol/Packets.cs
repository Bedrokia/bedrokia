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

namespace Bedrokia.Protocol;

/// <summary>
/// Bedrock packet ids for the protocol version in <see cref="ProtocolInfo"/>.
/// Source: gophertunnel (MIT) minecraft/protocol/packet/id.go at protocol 2193.
/// </summary>
public static class PacketId
{
    public const uint Login = 1;
    public const uint PlayStatus = 2;
    public const uint ServerToClientHandshake = 3;
    public const uint ClientToServerHandshake = 4;
    public const uint Disconnect = 5;
    public const uint ResourcePacksInfo = 6;
    public const uint ResourcePackStack = 7;
    public const uint ResourcePackClientResponse = 8;
    public const uint Text = 9;
    public const uint SetTime = 10;
    public const uint StartGame = 11;
    public const uint AddPlayer = 12;
    public const uint RemoveActor = 14;
    public const uint MovePlayer = 19;
    public const uint UpdateBlock = 21;
    public const uint LevelEvent = 25;
    public const uint ActorEvent = 27;
    public const uint MobEffect = 28;
    public const uint UpdateAttributes = 29;
    public const uint InventoryTransaction = 30;
    public const uint MobEquipment = 31;
    public const uint MobArmourEquipment = 32;
    public const uint Interact = 33;
    public const uint BlockPickRequest = 34;
    public const uint PlayerAction = 36;
    public const uint SetActorData = 39;
    public const uint SetActorLink = 41;
    public const uint Animate = 44;
    public const uint Respawn = 45;
    public const uint ContainerClose = 47;
    public const uint Transfer = 85;
    public const uint AdventureSettings = 55;
    public const uint BlockActorData = 56;
    public const uint LevelChunk = 58;
    public const uint SetPlayerGameType = 62;
    public const uint PlayerList = 63;
    public const uint RequestChunkRadius = 69;
    public const uint ChunkRadiusUpdated = 70;
    public const uint BossEvent = 74;
    public const uint CommandRequest = 77;
    public const uint PlayerSkin = 93;
    public const uint BookEdit = 97;
    public const uint NPCRequest = 98;
    public const uint ModalFormRequest = 100;
    public const uint ModalFormResponse = 101;
    public const uint ServerSettingsRequest = 102;
    public const uint ServerSettingsResponse = 103;
    public const uint SetLocalPlayerAsInitialised = 113;
    public const uint AvailableActorIdentifiers = 119;
    public const uint NetworkChunkPublisherUpdate = 121;
    public const uint BiomeDefinitionList = 122;
    public const uint LecternUpdate = 125;
    public const uint ClientCacheStatus = 129;
    public const uint ClientCacheBlobStatus = 135;
    public const uint Emote = 138;
    public const uint AnvilDamage = 141;
    public const uint NetworkSettings = 143;
    public const uint PlayerAuthInput = 144;
    public const uint CreativeContent = 145;
    public const uint ItemStackRequest = 147;
    public const uint EmoteList = 152;
    public const uint ItemRegistry = 162;
    public const uint FilterText = 163;
    public const uint SyncActorProperty = 165;
    public const uint SubChunkRequest = 175;
    public const uint RequestAbility = 184;
    public const uint RequestNetworkSettings = 193;
    public const uint SetPlayerInventoryOptions = 307;
    public const uint ServerBoundLoadingScreen = 312;
    public const uint JigsawStructureData = 313;
    public const uint ServerBoundDiagnostics = 315;
    // After 300 the ids are iota + 101 in gophertunnel id.go (IDCameraInstruction = 300): line number + 97.
    public const uint ClientboundDataStore = 330;
    public const uint ServerboundDataStore = 332;
    public const uint ClientboundDataDrivenUIShowScreen = 333;
    public const uint ClientboundDataDrivenUICloseScreen = 334;
    public const uint ClientboundDataDrivenUIReload = 335;
    public const uint ServerboundDataDrivenScreenClosed = 343;
    public const uint VoxelShapes = 337;
    public const uint SetPlayerFurnaceOptions = 351;
}

public static class ProtocolInfo
{
    /// <summary>Not validated against a real client yet.</summary>
    public const int Version = 2259;
    public const string GameVersion = "1.26.70"; // 1.26.71 keeps protocol 2259
}

public static class PlayStatus
{
    public const int LoginSuccess = 0;
    public const int LoginFailedClient = 1;
    public const int LoginFailedServer = 2;
    public const int PlayerSpawn = 3;
    public const int LoginFailedServerFull = 7;
}

public static class DisconnectReason
{
    public const int Unknown = 0;
    public const int ServerFull = 25;
    public const int NotAuthenticated = 46;
    public const int Kicked = 55;
    public const int Shutdown = 68;
}

public enum TextType : byte
{
    Raw = 0,
    Chat = 1,
    Popup = 3,
    Tip = 5,
    System = 6,
}

public enum MobEffectAction : byte
{
    Add = 1,
    Modify = 2,
    Remove = 3,
}

/// <summary>Encoders for the server-to-client packets Bedrokia sends. Each result starts with the packet header.</summary>
public static class Packets
{
    private static BedrockWriter Begin(uint id) => new BedrockWriter().VarUInt32(id);

    public static byte[] MobEffect(ulong runtimeEntityId, MobEffectAction action, int effectId, int amplifier, bool showParticles, int durationTicks, bool ambient = false) =>
        Begin(PacketId.MobEffect)
            .VarUInt64(runtimeEntityId)
            .Byte((byte)action)
            .VarInt32(effectId)
            .VarInt32(amplifier)
            .Bool(showParticles)
            .VarInt32(durationTicks)
            .VarUInt64(0)
            .Bool(ambient)
            .ToArray();

    public static byte[] NetworkSettings(ushort compressionThreshold) => Begin(PacketId.NetworkSettings)
        .UInt16(compressionThreshold)
        .UInt16(0) // flate
        .Bool(false).Byte(0).Float32(0) // client throttling off
        .Byte(0) // SCTP recovery profile: default (1.26.70, required)
        .ToArray();

    public static byte[] PlayStatus(int status) => Begin(PacketId.PlayStatus).Int32BE(status).ToArray();

    public static byte[] ServerToClientHandshake(string jwt) =>
        Begin(PacketId.ServerToClientHandshake).ByteArray(System.Text.Encoding.UTF8.GetBytes(jwt)).ToArray();

    /// <summary>Sends the client to another server (address and port), like typing it in the server list.</summary>
    public static byte[] Transfer(string address, ushort port) => Begin(PacketId.Transfer)
        .String(address)
        .UInt16(port)
        .Bool(false) // reload the world: false keeps the loading screen short
        .Bool(false) // no gathering join info (optional)
        .Bool(false) // no loading screen options (1.26.70, optional)
        .ToArray();

    public static byte[] Disconnect(int reason, string message) => Begin(PacketId.Disconnect)
        .VarInt32(reason)
        .Bool(false) // show the disconnection screen
        .String(message)
        .String("") // filtered message
        .ToArray();

    public static byte[] ResourcePacksInfo() => Begin(PacketId.ResourcePacksInfo)
        .Bool(false).Bool(false).Bool(false).Bool(false) // pack required, addons, scripts, force-disable vibrant visuals
        .EmptyUuid().String("") // world template
        .VarUInt32(0) // packs
        .ToArray();

    public static byte[] ResourcePackStack() => Begin(PacketId.ResourcePackStack)
        .Bool(false)
        .VarUInt32(0) // packs
        .String(ProtocolInfo.GameVersion)
        .UInt32(0) // experiments
        .Bool(false).Byte(0) // experiments toggled, editor packs (1.26.70: bit flags)
        .ToArray();

    public static byte[] JigsawStructureData() => Begin(PacketId.JigsawStructureData)
        .Bytes(new NbtWriter(network: true).BeginCompound()
            .EmptyList("processors", NbtWriter.TagCompound)
            .EmptyList("template_pools", NbtWriter.TagCompound)
            .EmptyList("jigsaws", NbtWriter.TagCompound)
            .EmptyList("structure_sets", NbtWriter.TagCompound)
            .EndCompound().ToArray())
        .ToArray();

    /// <summary>
    /// VoxelShapes with the vanilla shapes (Dragonfly's voxel_shapes.nbt, MIT): since 1.26.70 the blocks that refer to a
    /// shape lose their collision without it. Layout from gophertunnel (MIT) protocol/voxel.go.
    /// </summary>
    public static byte[] VoxelShapes(OrderedDictionary<string, object> data)
    {
        static List<object> List(OrderedDictionary<string, object> from, string key) => ((NbtList)from[key]).Values;
        var shapes = List(data, "shapes");
        var w = Begin(PacketId.VoxelShapes).VarUInt32((uint)shapes.Count);
        foreach (OrderedDictionary<string, object> shape in shapes)
        {
            var cells = (OrderedDictionary<string, object>)shape["cells"];
            w.Byte((byte)cells["x_size"]).Byte((byte)cells["y_size"]).Byte((byte)cells["z_size"])
                .ByteArray(List(cells, "storage").Select(cell => (byte)cell).ToArray());
            foreach (var axis in new[] { "x_coordinates", "y_coordinates", "z_coordinates" })
            {
                var coordinates = List(shape, axis);
                w.VarUInt32((uint)coordinates.Count);
                foreach (float coordinate in coordinates)
                    w.Float32(coordinate);
            }
        }
        var names = List(data, "name_map");
        w.VarUInt32((uint)names.Count);
        foreach (OrderedDictionary<string, object> name in names)
            w.String((string)name["name"]).UInt16((ushort)(short)name["id"]);
        return w.UInt16((ushort)(short)data["custom_shape_count"]).ToArray();
    }

    public static byte[] ChunkRadiusUpdated(int radius) => Begin(PacketId.ChunkRadiusUpdated).VarInt32(radius).ToArray();

    public static byte[] NetworkChunkPublisherUpdate(int x, int y, int z, uint radiusBlocks) => Begin(PacketId.NetworkChunkPublisherUpdate)
        .BlockPos(x, y, z).VarUInt32(radiusBlocks).UInt32(0)
        .ToArray();

    public static byte[] LevelChunk(int chunkX, int chunkZ, uint subChunkCount, byte[] payload, int dimension = 0) => Begin(PacketId.LevelChunk)
        .VarInt32(chunkX).VarInt32(chunkZ)
        .VarInt32(dimension) // 0 overworld, 1 nether
        .VarUInt32(subChunkCount)
        .Bool(false) // no sub-chunk limit
        .Bool(false) // blob cache disabled
        .VarUInt32(0) // blob hashes
        .ByteArray(payload)
        .Bool(false) // client biome update (1.26.60)
        .ToArray();

    public static byte[] SetPlayerGameType(int gameMode) => Begin(PacketId.SetPlayerGameType).VarInt32(gameMode).ToArray();

    public static byte[] SetTime(int time) => Begin(PacketId.SetTime).VarInt32(time).ToArray();

    /// <summary>LevelEvent (id 25): event type, position (block centre for block events), data.</summary>
    public static byte[] LevelEvent(int eventType, int x, int y, int z, int data) =>
        Begin(PacketId.LevelEvent).VarInt32(eventType).Vec3(x + 0.5f, y + 0.5f, z + 0.5f).VarInt32(data).ToArray();

    public sealed record BiomeDefinition(string Name, float Temperature, float Downfall, float Depth, float Scale, int WaterColour, string[] Tags);

    /// <summary>
    /// BiomeDefinitionList with every vanilla biome, sorted by id, BiomeID -1 (vanilla), as Dragonfly (MIT) sends it.
    /// The client must receive the complete list: a partial one makes it fail to join.
    /// Layout from gophertunnel (MIT) packet/biome_definition_list.go.
    /// </summary>
    public static byte[] BiomeDefinitionList(IReadOnlyList<BiomeDefinition> biomes)
    {
        var strings = new List<string>();
        var index = new Dictionary<string, short>();
        short Intern(string s)
        {
            if (!index.TryGetValue(s, out var i))
            {
                i = (short)strings.Count;
                index[s] = i;
                strings.Add(s);
            }
            return i;
        }
        foreach (var b in biomes)
            Intern(b.Name); // names first, as Dragonfly does

        var w = Begin(PacketId.BiomeDefinitionList).VarUInt32((uint)biomes.Count);
        foreach (var b in biomes)
        {
            w.Int16(Intern(b.Name)).Int16(-1)
                .Float32(b.Temperature).Float32(b.Downfall).Float32(0) // foliage snow
                .Float32(b.Depth).Float32(b.Scale)
                .Int32(b.WaterColour)
                .Bool(b.Downfall > 0)
                .Bool(true).VarUInt32((uint)b.Tags.Length);
            foreach (var tag in b.Tags)
                w.UInt16((ushort)Intern(tag));
            w.Bool(false); // no client-side chunk generation data
        }
        w.VarUInt32((uint)strings.Count);
        foreach (var s in strings)
            w.String(s);
        return w.ToArray();
    }

    /// <summary>Flags: 1 = update neighbours, 2 = network.</summary>
    /// <param name="layer">0: the block; 1: the water in the same place (waterlogging).</param>
    public static byte[] UpdateBlock(int x, int y, int z, uint networkBlockId, uint layer = 0) => Begin(PacketId.UpdateBlock)
        .BlockPos(x, y, z).VarUInt32(networkBlockId).VarUInt32(3).VarUInt32(layer)
        .ToArray();

    public static byte[] RemoveActor(long entityId) => Begin(PacketId.RemoveActor).VarInt64(entityId).ToArray();

    /// <summary>Mode 0 = normal (smooth), 1 = reset (teleport).</summary>
    public static byte[] MovePlayer(long entityId, float x, float y, float z, float pitch, float yaw, float headYaw, bool teleport, bool onGround) =>
        Begin(PacketId.MovePlayer)
            .VarUInt64((ulong)entityId)
            .Vec3(x, y, z)
            .Float32(pitch).Float32(yaw).Float32(headYaw)
            .Byte(teleport ? (byte)1 : (byte)0)
            .Bool(onGround)
            .VarUInt64(0) // ridden entity
            .Bool(false) // no teleport data
            .VarUInt64(0) // tick
            .ToArray();

    public static byte[] Text(TextType type, string message, string source = "")
    {
        // gophertunnel Text: the category goes with the type: popups are "message with parameters" and carry a
        // parameter list (sent as "message only" before: the client kicked with "Invalid enum value").
        var writer = Begin(PacketId.Text)
            .Bool(false) // needs translation
            .Byte(type switch { TextType.Chat => 1, TextType.Popup => 2, _ => 0 }) // authored / with parameters / message only
            .Byte((byte)type);
        if (type == TextType.Chat)
            writer.String(source);
        // An empty text is a malformed packet for the client, which disconnects (an empty line in a plugin's help).
        writer.String(message.Length == 0 ? "§r" : message);
        if (type == TextType.Popup)
            writer.VarUInt32(0).Bool(false); // no parameters, not queued (1.26.70)
        return writer
            .String("") // xuid
            .String("") // platform chat id
            .Bool(false) // no filtered message
            .ToArray();
    }

    /// <summary>Values that change per player or world; everything else uses fixed defaults.</summary>
    public sealed record CustomBlockDefinition(string Name, OrderedDictionary<string, object> Nbt);

    /// <summary>Values that change per player or world; everything else uses fixed defaults.</summary>
    public sealed record StartGameData(
        long EntityId,
        int GameMode,
        float X, float Y, float Z,
        int SpawnX, int SpawnY, int SpawnZ,
        string WorldName,
        long Time,
        int Difficulty = 2,
        bool DaylightCycle = true,
        int Dimension = 0,
        IReadOnlyList<CustomBlockDefinition>? CustomBlocks = null,
        bool HideArmourButton = true);

    /// <summary>Field order from gophertunnel (MIT) packet/start_game.go at protocol 2193.</summary>
    public static byte[] StartGame(StartGameData d)
    {
        var w = Begin(PacketId.StartGame)
            .VarInt64(d.EntityId) // unique id
            .VarUInt64((ulong)d.EntityId) // runtime id
            .VarInt32(d.GameMode)
            .Vec3(d.X, d.Y, d.Z)
            .Float32(0).Float32(0) // pitch, yaw
            .Int64(0) // seed
            .Int16(0).String("") // spawn biome type, user defined biome
            .VarInt32(d.Dimension) // 0 overworld, 1 nether
            .VarInt32(1) // generator: infinite
            .VarInt32(d.GameMode) // world game mode
            .Bool(false) // hardcore
            .VarInt32(d.Difficulty) // 0 peaceful .. 3 hard
            .BlockPos(d.SpawnX, d.SpawnY, d.SpawnZ)
            .Bool(true) // achievements disabled
            .VarInt32(0).Bool(false).Bool(false) // editor world type, created in / exported from editor
            .Byte(0) // editor level migration version: legacy (1.26.60)
            .VarInt32(0) // day cycle lock time
            .VarUInt32(0).Bool(false).String("") // education offer, features, product id
            .Float32(0).Float32(0) // rain, lightning
            .Bool(false) // confirmed platform locked content
            .Bool(true).Bool(true) // multiplayer, LAN broadcast
            .VarInt32(0).VarInt32(0) // XBL / platform broadcast mode
            .Bool(true) // commands enabled
            .Bool(false) // texture pack required
            // Game rules (name, editable, type 1 = bool, value). Without recipesunlock=false the client treats every
            // recipe as locked and refuses to craft.
            .VarUInt32(5)
            .String("dodaylightcycle").Bool(false).VarUInt32(1).Bool(d.DaylightCycle)
            .String("showcoordinates").Bool(false).VarUInt32(1).Bool(true)
            .String("recipesunlock").Bool(false).VarUInt32(1).Bool(false)
            .String("dolimitedcrafting").Bool(false).VarUInt32(1).Bool(false)
            .String("invisiblearmor").Bool(false).VarUInt32(1).Bool(d.HideArmourButton) // the eye button that hides the armour
            .UInt32(0) // experiments
            .Bool(false).Bool(false).Bool(false) // experiments toggled, bonus chest, start with map
            .Byte(1) // player permissions: member
            .Int32(4) // server chunk tick radius
            .Bool(false).Bool(false).Bool(false) // locked behaviour pack, locked texture pack, from locked template
            .Bool(false).Bool(false).Bool(false) // MSA gamertags only, from world template, template settings locked
            .Bool(false).Bool(false).Bool(false).Bool(false) // only v1 villagers, persona, custom skins disabled, emote chat muted
            .String(ProtocolInfo.GameVersion) // base game version, as Dragonfly
            .Int32(0).Int32(0) // limited world width, depth
            .Bool(false) // new nether
            .String("").String("") // education shared resource URI
            .Bool(false) // force experimental gameplay: absent
            .Byte(0) // chat restriction level
            .Bool(false) // disable player interactions
            .VarInt32(0).Bool(false) // editor connection policy, anonymous block drops
            .String("").String(d.WorldName).String("") // level id, world name, template content identity
            .Bool(false) // trial
            .VarInt32(0).Bool(true) // movement: rewind history size, server authoritative block breaking (as Dragonfly)
            .Int64(d.Time)
            .VarInt32(0); // enchantment seed

        if (d.CustomBlocks is { Count: > 0 } customBlocks)
        {
            w.VarUInt32((uint)customBlocks.Count);
            foreach (var b in customBlocks)
                w.String(b.Name).Bytes(Nbt.Write(b.Nbt, network: true));
        }
        else
        {
            w.VarUInt32(0);
        }

        return w.String(Guid.NewGuid().ToString()) // multiplayer correlation id
        .Bool(true) // server authoritative inventory (ItemStackRequest)
        .String(ProtocolInfo.GameVersion)
        .Bytes(NbtWriter.EmptyNetworkCompound()) // property data
        .UInt64(0) // server block state checksum
        .EmptyUuid() // world template id
        .Bool(false) // client side generation
        .Bool(true) // block network ids are hashes
        .Bool(false) // server authoritative sound
        .Bool(false) // server join information: absent
        .String("").String("").String("").String("") // server, scenario, world, owner ids
        .ToArray();
    }

    public static byte[] Emote(ulong runtimeId, string emoteId, byte flags) => Begin(PacketId.Emote)
        .VarUInt64(runtimeId)
        .String(emoteId)
        .VarUInt32(0).String("").String("") // length in ticks, xuid, platform id
        .Byte(flags)
        .ToArray();

    /// <summary>
    /// Sends the list of available actor identifiers and entity definitions to the client.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/available_actor_identifiers.go
    /// </summary>
    /// <param name="nbt">NBT compound containing the "idlist" list of entity definition compounds.</param>
    public static byte[] AvailableActorIdentifiers(OrderedDictionary<string, object> nbt) =>
        Begin(PacketId.AvailableActorIdentifiers)
            .Bytes(Nbt.Write(nbt, network: true))
            .ToArray();

    /// <summary>
    /// Synchronizes entity property definitions and values across all entity types to the client.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/sync_actor_property.go
    /// </summary>
    /// <param name="nbt">NBT compound containing entity property metadata.</param>
    public static byte[] SyncActorProperty(OrderedDictionary<string, object> nbt) =>
        Begin(PacketId.SyncActorProperty)
            .Bytes(Nbt.Write(nbt, network: true))
            .ToArray();

    /// <summary>
    /// Establishes or removes a vehicle/rider link between two entities.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/set_actor_link.go
    /// </summary>
    /// <param name="vehicleId">The unique ID of the mount/vehicle.</param>
    /// <param name="riderId">The unique ID of the passenger/rider.</param>
    /// <param name="linkType">0 = none/remove, 1 = riding, 2 = passenger.</param>
    /// <param name="immediate">Whether to update the link immediately without smooth interpolation.</param>
    /// <param name="riderInitiated">True if the rider initiated the link action.</param>
    public static byte[] SetActorLink(long vehicleId, long riderId, byte linkType, bool immediate, bool riderInitiated) =>
        Begin(PacketId.SetActorLink)
            .VarInt64(vehicleId)
            .VarInt64(riderId)
            .Byte(linkType)
            .Bool(immediate)
            .Bool(riderInitiated)
            .Float32(0) // angular velocity of the vehicle
            .ToArray();

    /// <summary>
    /// Displays a boss health bar and title on client screens.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/boss_event.go (BossEventShow)
    /// </summary>
    /// <param name="bossEntityId">The unique ID of the boss entity.</param>
    /// <param name="title">Title displayed above the health bar.</param>
    /// <param name="healthPercent">Current health ratio (0.0f to 1.0f).</param>
    /// <param name="darkenSky">Unused: the packet no longer carries it.</param>
    public static byte[] BossEventShow(long bossEntityId, string title, float healthPercent, bool darkenSky = false) =>
        Begin(PacketId.BossEvent)
            .VarInt64(bossEntityId)
            .Byte(0).String(title).String("").Float32(healthPercent) // event, title, filtered title, health
            .Byte(0).Byte(0) // colour, overlay
            .ToArray();

    /// <summary>
    /// Removes a boss health bar from client screens.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/boss_event.go (BossEventHide)
    /// </summary>
    /// <param name="bossEntityId">The unique ID of the boss entity.</param>
    public static byte[] BossEventHide(long bossEntityId) =>
        Begin(PacketId.BossEvent)
            .VarInt64(bossEntityId)
            .Byte(2).String("").String("").Float32(0).Byte(0).Byte(0) // every event carries every field
            .ToArray();

    /// <summary>
    /// Updates the health bar percentage of a boss on client screens.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/boss_event.go (BossEventHealthPercentage)
    /// </summary>
    /// <param name="bossEntityId">The unique ID of the boss entity.</param>
    /// <param name="healthPercent">Current health ratio (0.0f to 1.0f).</param>
    public static byte[] BossEventHealth(long bossEntityId, float healthPercent) =>
        Begin(PacketId.BossEvent)
            .VarInt64(bossEntityId)
            .Byte(4).String("").String("").Float32(healthPercent).Byte(0).Byte(0)
            .ToArray();

    /// <summary>
    /// Updates the display title of a boss health bar.
    /// Source: gophertunnel (MIT) minecraft/protocol/packet/boss_event.go (BossEventTitle)
    /// </summary>
    /// <param name="bossEntityId">The unique ID of the boss entity.</param>
    /// <param name="title">New title for the boss bar.</param>
    public static byte[] BossEventTitle(long bossEntityId, string title) =>
        Begin(PacketId.BossEvent)
            .VarInt64(bossEntityId)
            .Byte(5).String(title).String("").Float32(0).Byte(0).Byte(0)
            .ToArray();
}

