using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bedrokia.Protocol;
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>The others see a player's own skin, trusted, whenever they are shown the player again.</summary>
public class PlayerSkinTests
{
    private sealed class RecordingTransport : IGameTransport
    {
        public List<byte[]> Batches { get; } = [];
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 19132);
        public ECDsa? PeerPublicKey => null;
        public void Send(byte[] batch) => Batches.Add(batch);
        public void Disconnect(string reason) { }
        public bool Sent(byte[] bytes) => Batches.Any(b => b.AsSpan().IndexOf(bytes) >= 0);
    }

    private static byte[] Image(byte fill) => Enumerable.Repeat(fill, 64 * 64 * 4).ToArray();

    // What a client with a skin of its own sends: not trusted, not an override.
    private static byte[] LoginSkin(byte fill) => PlayerPackets.Skin(JsonSerializer.SerializeToElement(new
    {
        SkinId = "mine", SkinResourcePatch = Convert.ToBase64String("{}"u8), SkinImageWidth = 64, SkinImageHeight = 64,
        SkinData = Convert.ToBase64String(Image(fill)), PersonaSkin = true, TrustedSkin = false, OverrideSkin = false, ProfileHash = "hash",
        AnimatedImageData = new[] { new { ImageWidth = 1, ImageHeight = 1, Image = Convert.ToBase64String(new byte[4]), Type = 1, Frames = 2f, AnimationExpression = 1 } },
    }));

    private static (BedrokiaServer Server, BedrockConnection Player, RecordingTransport Other) Join()
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        BedrockConnection Add(RecordingTransport client, long id)
        {
            var player = new BedrockConnection(server, client, id) { Position = (8.5f, 100, 8.5f), IsInGame = true };
            player.Info = new PlayerInfo(Guid.NewGuid(), id, "player" + id, "", 1, LoginSkin((byte)id));
            server.AddPlayer(player);
            return player;
        }
        var other = new RecordingTransport();
        Add(other, 101);
        return (server, Add(new RecordingTransport(), 100), other);
    }

    [Fact]
    public void A_skin_is_sent_trusted_whatever_the_client_says_and_reads_back_the_same()
    {
        var skin = LoginSkin(7);
        // Premium, persona, cape on classic, primary user, override, then trusted and the profile hash.
        Assert.Equal([0, 1, 0, 0, 1, .. new BedrockWriter().String("True").String("hash").ToArray()], skin[^15..]);
        var reader = new BedrockReader(skin);
        var again = PlayerPackets.Skin(ref reader);
        Assert.Equal(0, reader.Remaining);
        Assert.Equal(skin[37..], again[37..]); // all but the id, new each time
        Assert.Throws<InvalidDataException>(() =>
        {
            var truncated = new BedrockReader(skin.AsSpan(0, 5000));
            PlayerPackets.Skin(ref truncated);
        });
    }

    [Fact]
    public void The_skin_follows_the_player_after_a_death_and_a_vanish()
    {
        var (_, player, other) = Join();
        player.Vanished = true;
        player.Vanished = false;
        Assert.True(other.Sent(Image(100)));

        other.Batches.Clear();
        player.Damage(1000, 0, 0, armour: false);
        Assert.True(player.Dead);
        var respawn = new BedrockReader(new BedrockWriter().Vec3(0, 0, 0).Byte(2).VarUInt64(100).ToArray());
        player.OnRespawnRequest(ref respawn);
        Assert.False(player.Dead);
        Assert.True(other.Sent(Image(100)));
    }

    [Fact]
    public void A_skin_changed_in_game_reaches_the_others()
    {
        var (_, player, other) = Join();
        // Another player's UUID in the packet: the sender's own is used.
        var body = new BedrockWriter().EmptyUuid().Bytes(LoginSkin(9)).String("").String("").ToArray();
        var reader = new BedrockReader(body);
        player.HandleInGamePacket(PacketId.PlayerSkin, ref reader);
        Assert.True(other.Sent(new BedrockWriter().VarUInt32(PacketId.PlayerSkin).Uuid(player.Info!.Uuid).ToArray()));
        Assert.True(other.Sent(Image(9)));

        var kept = player.Info;
        reader = new BedrockReader(body.AsSpan(0, 5000));
        player.HandleInGamePacket(PacketId.PlayerSkin, ref reader); // truncated: ignored
        Assert.Same(kept, player.Info);
    }
}
