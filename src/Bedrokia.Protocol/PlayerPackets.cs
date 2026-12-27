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

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bedrokia.Protocol;

/// <summary>What other clients need to display a player.</summary>
public sealed record PlayerInfo(Guid Uuid, long EntityId, string Name, string Xuid, int BuildPlatform, byte[] Skin);

/// <summary>
/// Player list, AddPlayer and skins. Field order from gophertunnel (MIT) at protocol 2193
/// (packet/add_player.go, player.go PlayerListEntry, skin.go).
/// </summary>
public static class PlayerPackets
{
    private const int MaxImageBytes = 512 * 512 * 4;

    // A client leaves ("enum value is deprecated") on a platform it no longer knows, 7 (Windows 10) for one, and the value comes
    // from the login of another player: only the current ones pass, the rest is -1, unknown. Values from gophertunnel (MIT) os.go.
    private static int Platform(int platform) => platform is >= 1 and <= 4 or 8 or >= 11 and <= 13 or 15 ? platform : -1;

    /// <summary>UUID as Bedrock writes it: each 8-byte half little-endian, most significant half first.</summary>
    public static BedrockWriter Uuid(this BedrockWriter writer, Guid uuid)
    {
        var b = uuid.ToByteArray(bigEndian: true);
        Span<byte> wire = stackalloc byte[16];
        for (var i = 0; i < 8; i++)
        {
            wire[i] = b[7 - i];
            wire[8 + i] = b[15 - i];
        }
        return writer.Bytes(wire);
    }

    /// <summary>
    /// Entity metadata of a living player. Without the "breathing" flag and air values the client shows the
    /// oxygen bubbles permanently, as if underwater. Keys, flags and types from gophertunnel (MIT) entity_metadata.go.
    /// </summary>
    /// <param name="seatY">Riding: the height of the seat above the vehicle (riding flag and seat offset); null otherwise.</param>
    /// <param name="actionFlags">Sneaking, sprinting, swimming, gliding...: what the others see the player do.</param>
    /// <param name="flagsTwo">The flags from 64: a raised shield (72, 73).</param>
    /// <param name="hideArmour">Hide armour flag (132). Flags from 128 are in a third long, key 139 (CloudburstMC Protocol, Bedrock_v975 and v2259).</param>
    public static BedrockWriter PlayerMetadata(this BedrockWriter w, string name, bool showName = true, float? seatY = null, long actionFlags = 0,
        int air = 300, bool breathing = true, bool hideArmour = false, bool crawling = false, long flagsTwo = 0)
    {
        const int typeByte = 0, typeInt16 = 1, typeFloat = 3, typeString = 4, typeInt64 = 7, typeVec3 = 8;
        const long nameFlags = 1L << 14; // show name (when looked at), not "always show name": it showed through everything
        var flags = (showName ? nameFlags : 0) | (breathing ? 1L << 35 : 0) | (1L << 19) | (1L << 48) | (1L << 49) // breathing, can climb (else ladders and vines do nothing), collision, gravity
                    | (seatY is null ? 0 : 1L << 2) // riding
                    | actionFlags;
        void Key(uint key, uint type) => w.VarUInt32(key).VarUInt32(type).Byte((byte)type); // type + legacy type byte

        w.VarUInt32(seatY is null ? 10u : 11u);
        if (seatY is { } seat)
        {
            Key(56, typeVec3); w.Vec3(0, seat, 0); // seat offset
        }
        Key(0, typeInt64); w.VarInt64(flags);
        Key(4, typeString); w.String(showName ? name : ""); // a player's name shows even without the flags: hidden = no name
        Key(7, typeInt16); w.Int16((short)air); // air supply
        Key(38, typeFloat); w.Float32(1); // scale
        Key(42, typeInt16); w.Int16(300); // max air supply
        Key(53, typeFloat); w.Float32(0.6f); // width
        Key(54, typeFloat); w.Float32(crawling || (actionFlags & (1L << 32 | 1L << 57)) != 0 ? 0.6f : 1.8f); // height: lying down when crawling, gliding or swimming
        Key(81, typeByte); w.Byte((byte)((flags >> 15) & 1)); // always show name: the flag alone does nothing; always sent so that it ends
        Key(92, typeInt64); w.VarInt64(flagsTwo | (crawling ? 1L << (114 - 64) : 0)); // flags from 64: crawling (114), always sent so that it ends
        Key(139, typeInt64); w.VarInt64(hideArmour ? 1L << (132 - 128) : 0); // always sent: 0 shows the armour again
        return w;
    }

    /// <summary>
    /// UpdateAttributes for a player: walk speed, health, hunger and experience. Without it the client has no
    /// movement speed and walks too slowly; sent again it stops a sprint, so null leaves it out. Names and defaults from Dragonfly (MIT) session/player.go.
    /// </summary>
    public static byte[] PlayerAttributes(long entityId, float health, float food, float saturation, int level = 0, float progress = 0, float? speed = 0.1f, float maxHealth = 20f, float absorption = 0)
    {
        (string Name, float Max, float Value, float Default)[] walk = speed is { } walkSpeed ? [("minecraft:movement", float.MaxValue, walkSpeed, 0.1f)] : [];
        (string Name, float Max, float Value, float Default)[] attributes =
        [
            .. walk,
            ("minecraft:health", maxHealth, health, maxHealth),
            ("minecraft:absorption", float.MaxValue, absorption, 0),
            ("minecraft:player.hunger", 20, food, 20),
            ("minecraft:player.saturation", 20, saturation, 20),
            ("minecraft:player.exhaustion", 5, 0, 0),
            ("minecraft:player.level", 24791, level, 0),
            ("minecraft:player.experience", 1, progress, 0),
        ];
        var w = new BedrockWriter().VarUInt32(PacketId.UpdateAttributes).VarUInt64((ulong)entityId).VarUInt32((uint)attributes.Length);
        foreach (var (name, max, value, def) in attributes)
            w.Float32(0).Float32(max).Float32(value).Float32(0).Float32(max).Float32(def).String(name).VarUInt32(0); // no modifiers
        return w.VarUInt64(0).ToArray(); // tick
    }

    /// <summary>SetActorData for an entity's metadata (here: a player, including the receiving client itself).</summary>
    public static byte[] SetPlayerData(long entityId, string name, bool showName = true, float? seatY = null, long actionFlags = 0,
        int air = 300, bool breathing = true, bool hideArmour = false, bool crawling = false, long flagsTwo = 0) => new BedrockWriter().VarUInt32(PacketId.SetActorData)
        .VarUInt64((ulong)entityId)
        .PlayerMetadata(name, showName, seatY, actionFlags, air, breathing, hideArmour, crawling, flagsTwo)
        .VarUInt32(0).VarUInt32(0) // entity properties
        .VarUInt64(0) // tick
        .ToArray();

    public static byte[] PlayerListAdd(IReadOnlyCollection<PlayerInfo> players)
    {
        var w = new BedrockWriter().VarUInt32(PacketId.PlayerList).VarUInt32((uint)players.Count);
        foreach (var p in players)
        {
            w.VarUInt32(1).Byte(0); // action variant: add (+ legacy byte)
            w.Uuid(p.Uuid)
                .VarInt64(p.EntityId)
                .String(p.Name)
                .String(p.Xuid)
                .String("") // PlayFab id (1.26.60: moved here from the skin)
                .String("") // platform chat id
                .Int32(Platform(p.BuildPlatform))
                .Bytes(p.Skin)
                .Bool(false).Bool(false).Bool(false) // teacher, host, sub-client
                .Int32BE(unchecked((int)0xFF000000)); // player colour (BE ARGB packing)
        }
        return w.ToArray();
    }

    public static byte[] PlayerListRemove(Guid uuid) => new BedrockWriter().VarUInt32(PacketId.PlayerList).VarUInt32(1)
        .VarUInt32(0).Byte(1) // action variant: remove (+ legacy byte)
        .Uuid(uuid)
        .ToArray();

    public static byte[] AddPlayer(PlayerInfo p, float x, float y, float z, float pitch, float yaw, int gameMode, bool showName = true, string? nameTag = null,
        long actionFlags = 0, bool hideArmour = false, bool crawling = false, long flagsTwo = 0) =>
        new BedrockWriter().VarUInt32(PacketId.AddPlayer)
            .Uuid(p.Uuid)
            .String(p.Name)
            .VarUInt64((ulong)p.EntityId)
            .String("") // platform chat id
            .Vec3(x, y, z)
            .Vec3(0, 0, 0) // velocity
            .Float32(pitch).Float32(yaw).Float32(yaw)
            .Int16(0).UInt16(0).VarUInt32(0).Bool(false).VarUInt32(0).VarUInt32(0) // held item: air
            .VarInt32(gameMode)
            .PlayerMetadata(nameTag ?? p.Name, showName, actionFlags: actionFlags, hideArmour: hideArmour, crawling: crawling, flagsTwo: flagsTwo)
            .VarUInt32(0).VarUInt32(0) // entity properties (int, float)
            .Int64(p.EntityId).Byte(1).Byte(0).VarUInt32(0) // abilities: member, normal commands, no layers
            .VarUInt32(0) // entity links
            .Bool(false) // passenger of block (1.26.60)
            .String("") // device id
            .Int32(Platform(p.BuildPlatform))
            .ToArray();

    /// <summary>
    /// PlayerSkin: shows <paramref name="p"/>'s skin again. The client only takes it for a player of its list, and can lose the
    /// skin of a player it removed: sent after each AddPlayer that has no PlayerList before it, with a new skin id each time,
    /// as Dragonfly (MIT) does (session/world.go ViewSkin, session_list.go skinToProtocol).
    /// </summary>
    public static byte[] PlayerSkin(PlayerInfo p)
    {
        var skin = new BedrockReader(p.Skin);
        skin.String(); // the previous skin id
        return new BedrockWriter(p.Skin.Length + 64).VarUInt32(PacketId.PlayerSkin)
            .Uuid(p.Uuid)
            .String(Guid.NewGuid().ToString()).Bytes(skin.Bytes(skin.Remaining))
            .String("").String("") // new and old skin names, unused
            .ToArray();
    }

    /// <summary>
    /// Encodes the skin carried in the client data of the Login packet.
    /// ponytail: persona pieces and their tints are not forwarded (the texture and geometry already hold the whole persona).
    /// </summary>
    /// <exception cref="InvalidDataException">Missing or inconsistent skin fields.</exception>
    public static byte[] Skin(JsonElement clientData)
    {
        try
        {
            string Str(string name) => clientData.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            uint UInt(string name) => clientData.TryGetProperty(name, out var v) && v.TryGetUInt32(out var u) ? u : 0;
            bool Bool(string name) => clientData.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            byte[] B64(string name) => Convert.FromBase64String(Str(name));

            var animations = clientData.TryGetProperty("AnimatedImageData", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(animation => new SkinAnimation(
                    new SkinImage(animation.GetProperty("ImageWidth").GetUInt32(), animation.GetProperty("ImageHeight").GetUInt32(),
                        Convert.FromBase64String(animation.GetProperty("Image").GetString()!)),
                    animation.GetProperty("Type").GetUInt32(),
                    animation.GetProperty("Frames").GetSingle(),
                    animation.TryGetProperty("AnimationExpression", out var e) ? e.GetUInt32() : 0)).ToList()
                : [];
            return Skin(B64("SkinResourcePatch"), new SkinImage(UInt("SkinImageWidth"), UInt("SkinImageHeight"), B64("SkinData")), animations,
                new SkinImage(UInt("CapeImageWidth"), UInt("CapeImageHeight"), B64("CapeData")),
                B64("SkinGeometryData"), B64("SkinGeometryDataEngineVersion"), B64("SkinAnimationData"), Str("CapeId"),
                Str("SkinId"), // full id
                Str("ArmSize") == "slim" ? (byte)0 : (byte)1, SkinColour(Str("SkinColor")),
                Bool("PremiumSkin"), Bool("PersonaSkin"), Bool("CapeOnClassicSkin"), Str("ProfileHash"));
        }
        catch (Exception e) when (e is FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("Malformed skin data.", e);
        }
    }

    /// <summary>Reads the skin of a PlayerSkin packet (a player changing skin in game) and encodes it like the one of the login.</summary>
    /// <exception cref="InvalidDataException">Inconsistent skin fields.</exception>
    public static byte[] Skin(ref BedrockReader r)
    {
        static SkinImage Image(ref BedrockReader r) => new((uint)r.Int32(), (uint)r.Int32(), r.ByteArray().ToArray());

        r.String(); // skin id
        var patch = r.ByteArray().ToArray();
        var image = Image(ref r);
        var animations = new List<SkinAnimation>();
        for (var left = r.VarUInt32(); left > 0; left--)
            animations.Add(new SkinAnimation(Image(ref r), r.VarUInt32(), r.Float32(), r.VarUInt32()));
        var cape = Image(ref r);
        byte[] geometry = r.ByteArray().ToArray(), engineVersion = r.ByteArray().ToArray(), animationData = r.ByteArray().ToArray();
        string capeId = r.String(), fullId = r.String();
        var armSize = r.Byte();
        var colour = r.Int32BE();
        for (var left = r.VarUInt32(); left > 0; left--) // persona pieces: id, type, pack, default, product
        {
            r.String();
            r.Bytes(4 + 16 + 1);
            r.String();
        }
        for (var left = r.VarUInt32(); left > 0; left--) // piece tints: type, four colours
        {
            r.String();
            r.Bytes(4 * 4);
        }
        bool premium = r.Bool(), persona = r.Bool(), capeOnClassic = r.Bool();
        r.Bytes(2); // primary user, override
        r.String(); // trusted
        return Skin(patch, image, animations, cape, geometry, engineVersion, animationData, capeId, fullId, armSize, colour, premium, persona,
            capeOnClassic, r.String());
    }

    private readonly record struct SkinImage(uint Width, uint Height, byte[] Rgba);
    private readonly record struct SkinAnimation(SkinImage Image, uint Type, float Frames, uint Expression);

    private static byte[] Skin(byte[] patch, SkinImage image, List<SkinAnimation> animations, SkinImage cape, byte[] geometry, byte[] engineVersion,
        byte[] animationData, string capeId, string fullId, byte armSize, int colour, bool premium, bool persona, bool capeOnClassic, string profileHash)
    {
        static void Image(BedrockWriter w, SkinImage i)
        {
            Check(i.Width, i.Height, i.Rgba);
            w.UInt32(i.Width).UInt32(i.Height).ByteArray(i.Rgba);
        }

        var w = new BedrockWriter(32 * 1024);
        w.String(Guid.NewGuid().ToString()).ByteArray(Json(patch)); // 1.26.60: PlayFab id left the skin
        Image(w, image);
        w.VarUInt32((uint)animations.Count);
        foreach (var animation in animations)
        {
            Image(w, animation.Image);
            w.VarUInt32(animation.Type).Float32(animation.Frames).VarUInt32(animation.Expression);
        }
        Image(w, cape);
        return w.ByteArray(Json(geometry))
            .ByteArray(engineVersion.Length == 0 ? Encoding.UTF8.GetBytes(ProtocolInfo.GameVersion) : engineVersion)
            .ByteArray(animationData.Length == 0 ? [] : Json(animationData))
            .String(capeId)
            .String(fullId)
            .Byte(armSize)
            .Int32BE(colour)
            .VarUInt32(0) // persona pieces
            .VarUInt32(0) // piece tint colours
            .Bool(premium)
            .Bool(persona)
            .Bool(capeOnClassic)
            .Bool(false) // primary user
            // Whatever the player's client says: the others show Steve instead of a skin that is not trusted ("Only allow
            // trusted skins", on by default) or not an override. Dragonfly (MIT) always sets both too.
            .Bool(true) // override
            .String("True") // trusted
            .String(profileHash)
            .ToArray();
    }

    /// <summary>
    /// A skin made by the server (an NPC): an RGBA image and, optionally, a custom geometry (a .geo.json file whose
    /// identifier is <paramref name="geometryName"/>). Encoded like the one of a player.
    /// </summary>
    /// <exception cref="InvalidDataException">The image does not match its size.</exception>
    public static byte[] CustomSkin(string skinId, int width, int height, byte[] rgba, string geometryName = "geometry.humanoid.custom", string geometryJson = "")
    {
        var patch = Encoding.UTF8.GetBytes("{\"geometry\":{\"default\":\"" + geometryName + "\"}}");
        return Skin(patch, new SkinImage((uint)width, (uint)height, rgba), [], new SkinImage(0, 0, []), Encoding.UTF8.GetBytes(geometryJson), [], [],
            "", skinId, 1, 0, false, false, false, ""); // 1: wide arms
    }

    // The client leaves ("must contain valid JSON") on a skin of the player list that breaks this: one player would make everyone leave.
    // Empty is not JSON either: "{}" then, as Dragonfly (MIT) does for a skin without a model (session_list.go).
    private static byte[] Json(byte[] json)
    {
        try
        {
            using var _ = JsonDocument.Parse(json);
            return json;
        }
        catch (JsonException)
        {
            return "{}"u8.ToArray();
        }
    }

    private static void Check(uint width, uint height, byte[] image)
    {
        if ((ulong)width * height * 4 != (ulong)image.Length || image.Length > MaxImageBytes)
            throw new InvalidDataException("Skin image size does not match its dimensions.");
    }

    // "#RRGGBB" → A | R<<8 | G<<16 | B<<24, written big-endian (BEARGB in gophertunnel).
    private static int SkinColour(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#' || !uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, null, out var rgb))
            return 0;
        uint r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
        return unchecked((int)(0xFF | (r << 8) | (g << 16) | (b << 24)));
    }
}
