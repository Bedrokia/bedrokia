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
using Bedrokia.Server;
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Tests;

/// <summary>Players without a client (BedrokiaServer.AddFakePlayer), played by a plugin.</summary>
public class FakePlayerTests
{
    private static readonly byte[] Skin = PlayerPackets.CustomSkin("fake", 64, 64, new byte[64 * 64 * 4]);

    private static BedrokiaServer NewServer(int maxPlayers = 20)
    {
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = true, MaxPlayers = maxPlayers, GameMode = GameMode.Survival },
            new Logger(LogLevel.Error, null));
        server.InitWorldForTesting();
        return server;
    }

    private static void TickUntil(BedrokiaServer server, Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            server.Tick();
            Thread.Sleep(10); // chunks are generated on other threads
        }
        Assert.True(done());
    }

    [Fact]
    public void It_joins_takes_hits_dies_respawns_and_leaves_like_a_player()
    {
        var server = NewServer();
        List<string> events = [];
        server.Events.PlayerJoin += e => events.Add("join " + e.Player.Name);
        server.Events.PlayerQuit += e => events.Add("quit " + e.Player.Name);
        List<uint> received = [];
        var uuid = Guid.NewGuid();
        var player = server.AddFakePlayer(uuid, "Bot", "", Skin, p => { lock (received) received.Add(new BedrockReader(p).VarUInt32()); })!;
        TickUntil(server, () => player.IsInGame);

        Assert.True(player.IsFake);
        Assert.Contains(player, server.Players);
        Assert.Equal(["join Bot"], events);
        Assert.Contains(PacketId.StartGame, received);
        Assert.Throws<InvalidOperationException>(() => server.AddFakePlayer(Guid.NewGuid(), "bot", "", Skin));

        // It moves as a client does, and a teleport of the same tick is not undone by the move of before.
        var (x, y, z) = player.Position;
        void Move(float to) => player.ReceiveFake(new BedrockWriter().VarUInt32(PacketId.PlayerAuthInput).Float32(0).Float32(90).Float32(to).Float32(y).Float32(z).ToArray());
        Move(x + 0.5f);
        Assert.Equal(x + 0.5f, player.Position.X);
        server.Events.Tick += _ => { if (events.Count == 1) { Move(x + 1); player.Teleport(x + 3, y - BedrockConnection.EyeHeight, z); events.Add("moved"); } };
        server.Tick();
        Assert.Equal(x + 3, player.Position.X);

        player.Damage(1000, 0, 0, armour: false);
        Assert.True(player.Dead);
        player.ReceiveFake(new BedrockWriter().VarUInt32(PacketId.Respawn).Vec3(0, 0, 0).Byte(2).VarUInt64((ulong)player.EntityId).ToArray());
        Assert.False(player.Dead);
        Assert.Equal(BedrockConnection.MaxHealth, player.Health);

        player.Disconnect("bye");
        server.Tick();
        Assert.Empty(server.Players);
        Assert.Equal("quit Bot", events[^1]);
        Assert.NotNull(PlayerData.Read(uuid)); // back at its place next time
    }

    [Fact]
    public void A_full_server_or_a_plugin_refuses_it()
    {
        var full = NewServer(maxPlayers: 1);
        Assert.NotNull(full.AddFakePlayer(Guid.NewGuid(), "One", "", Skin));
        Assert.Null(full.AddFakePlayer(Guid.NewGuid(), "Two", "", Skin));
        full.Tick();
        Assert.Equal("One", Assert.Single(full.Players).Name);

        var refusing = NewServer();
        refusing.Events.PlayerLogin += e => e.Cancel();
        Assert.Null(refusing.AddFakePlayer(Guid.NewGuid(), "Three", "", Skin));
        refusing.Tick();
        Assert.Empty(refusing.Players);
    }

    // 7 (Windows 10) made every real client leave: "enum value is deprecated" in packet 63.
    [Theory]
    [InlineData(7, -1)]
    [InlineData(0, -1)]
    [InlineData(99, -1)]
    [InlineData(-1, -1)]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    public void The_player_list_only_carries_platforms_the_client_knows(int platform, int sent)
    {
        var r = new BedrockReader(PlayerPackets.PlayerListAdd([new PlayerInfo(Guid.NewGuid(), 5, "Bot", "", platform, Skin)]));
        r.VarUInt32(); r.VarUInt32(); r.VarUInt32(); r.Bytes(1 + 16); r.VarInt64();
        r.String(); r.String(); r.String(); r.String();
        Assert.Equal(sent, r.Int32());
    }

    // An empty model made every real client leave: "Packet field must contain valid JSON" in packet 63.
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    public void A_skin_without_a_good_model_carries_valid_json(string model)
    {
        var r = new BedrockReader(PlayerPackets.CustomSkin("s", 64, 64, new byte[64 * 64 * 4], "geometry.x", model));
        r.String();
        System.Text.Json.JsonDocument.Parse(r.ByteArray().ToArray()).Dispose(); // resource patch
        r.Bytes(8); r.ByteArray(); // image
        r.VarUInt32(); // animations
        r.Bytes(8); r.ByteArray(); // cape
        Assert.Equal("{}", System.Text.Encoding.UTF8.GetString(r.ByteArray()));
    }
}
