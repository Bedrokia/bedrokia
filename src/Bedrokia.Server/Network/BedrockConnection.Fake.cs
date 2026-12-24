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

using System.Net;
using System.Security.Cryptography;
using Bedrokia.Protocol;
using Bedrokia.Protocol.Login;

namespace Bedrokia.Server.Network;

/// <summary>No network: the packets go, not encoded, to the plugin that plays the client.</summary>
internal sealed class FakeTransport(Action<byte[]>? received, Action<string> closed) : IGameTransport
{
    // 0.0.0.0, not the loopback: an address ban on a fake player must not hit the players of a local proxy.
    public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Any, 0);
    public ECDsa? PeerPublicKey => null;
    public void Receive(byte[] packet) => received?.Invoke(packet);
    public void Send(byte[] batch) { } // chunks, the only thing still sent as batches
    public void Disconnect(string reason) => closed(reason);
}

/// <summary>A player whose client is a plugin.</summary>
public sealed partial class BedrockConnection
{
    /// <summary>True for a player without a client, added by a plugin (<see cref="BedrokiaServer.AddFakePlayer"/>).</summary>
    public bool IsFake => _transport is FakeTransport;

    /// <summary>
    /// Handles <paramref name="packet"/> (id included) as if the client of this fake player had sent it: moves, hits,
    /// chat, respawn... follow the same rules as for everyone. Game thread only.
    /// </summary>
    /// <exception cref="InvalidOperationException">The player is a real one.</exception>
    public void ReceiveFake(byte[] packet)
    {
        if (!IsFake)
            throw new InvalidOperationException($"{Name} is not a fake player.");
        Handle(packet);
    }

    // The login of a real client, without what only the network needs.
    internal bool LogInFake(PlayerIdentity identity, byte[] skin)
    {
        Identity = identity;
        Info = new PlayerInfo(identity.Uuid, EntityId, identity.Name, identity.Xuid, -1, skin); // -1: unknown device; the client leaves on a deprecated one (7, Windows 10)
        if (!_server.TryReserveSlot(this))
        {
            _transport.Disconnect("server full");
            return false;
        }
        CompleteLogin(); // a plugin may refuse it
        if (_stage != Stage.ResourcePacks)
            return false;
        Handle(new BedrockWriter().VarUInt32(PacketId.ResourcePackClientResponse).VarUInt32(3).ToArray());
        Handle(new BedrockWriter().VarUInt32(PacketId.RequestChunkRadius).VarInt32(2).ToArray());
        return true;
    }

    private static readonly byte[] InitialisedPacket = new BedrockWriter().VarUInt32(PacketId.SetLocalPlayerAsInitialised).ToArray();
}
