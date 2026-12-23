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
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Bedrokia.Transport.NetherNet;
using SIPSorcery.Net;
using Xunit.Abstractions;

namespace Bedrokia.Tests;

/// <summary>Download speed of far away players: the server's packets go through a UDP relay that delays and loses some.</summary>
public sealed class NetherNetThroughputTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly HttpClient Http = new();

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(0, 8)]
    public async Task Far_player_downloads_faster_than_one_burst_per_50_ms(int lossPercent, int players)
    {
        const int messageSize = 500_000, messages = 4;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var stop = new CancellationTokenSource();
        using var listener = new NetherNetListener(new IPEndPoint(IPAddress.Loopback, 0), key, _ => throw new InvalidOperationException(), true, null, sharedUdpPort: 0);
        _ = listener.RunAsync(stop.Token);
        var sessions = new ConcurrentBag<NetherNetSession>();
        var connected = new CountdownEvent(players);
        listener.SessionOpened += session => session.Connected += s =>
        {
            sessions.Add(s);
            connected.Signal();
        };

        var relays = new List<DelayRelay>();
        var peers = new List<RTCPeerConnection>();
        try
        {
            var received = new long[players];
            var done = new CountdownEvent(players);
            for (var i = 0; i < players; i++)
            {
                var player = i;
                var relay = new DelayRelay(listener.SharedUdpPort!.Value, TimeSpan.FromMilliseconds(50), lossPercent, seed: i);
                relays.Add(relay);
                var peer = new RTCPeerConnection(new RTCConfiguration { certificates2 = [NetherNetListener.CreateDtlsCertificate()] });
                peers.Add(peer);
                var reliable = await peer.createDataChannel(NetherNetSession.ReliableLabel, new RTCDataChannelInit { ordered = true });
                await peer.createDataChannel(NetherNetSession.UnreliableLabel, new RTCDataChannelInit { ordered = false, maxRetransmits = 0 });
                reliable.onmessage += (_, _, data) =>
                {
                    if ((received[player] += data.Length - 1) == messageSize * messages)
                        done.Signal();
                };
                var offer = peer.createOffer();
                await peer.setLocalDescription(offer);
                // Neither side may learn the other's real address, or ICE would go around the relay.
                var hidden = string.Join("\r\n", offer.sdp.Split("\r\n").Where(l => !l.StartsWith("a=candidate:", StringComparison.Ordinal)));
                using var response = await Http.PostAsync($"http://{listener.LocalEndPoint}/v1/join/{i + 1}", new StringContent(hidden));
                var answer = NetherNetListener.WithPublicAddress(await response.Content.ReadAsStringAsync(), IPAddress.Loopback, relay.Port);
                Assert.Equal(SetDescriptionResultEnum.OK, peer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = answer }));
            }
            Assert.True(connected.Wait(Timeout), "not connected");

            var clock = Stopwatch.StartNew();
            foreach (var session in sessions)
                for (var i = 0; i < messages; i++)
                    session.Send(new byte[messageSize]);
            var finished = done.Wait(Timeout);
            var speed = received.Sum() / 1000.0 / clock.Elapsed.TotalSeconds / players;
            output.WriteLine($"100 ms round trip, {lossPercent}% loss, {players} player(s): {speed:F0} KB/s each, {relays.Sum(r => r.Lost)} packets lost");
            Assert.True(finished, $"only {received.Sum()} bytes received");
            // SIPSorcery's 50 ms burst period gave 111 to 135 KB/s here; a loss must slow the sender down, so only the clean link has a floor.
            if (lossPercent == 0)
                Assert.True(speed > 145, $"{speed:F0} KB/s");
        }
        finally
        {
            stop.Cancel();
            peers.ForEach(p => p.close());
            relays.ForEach(r => r.Dispose());
        }
    }

    /// <summary>A UDP relay between one client and the server: every packet arrives late, some never.</summary>
    private sealed class DelayRelay : IDisposable
    {
        private readonly Socket _client = Bind(), _server = Bind();
        private readonly IPEndPoint _serverAddress;
        private volatile EndPoint? _clientAddress;
        private readonly long _delay;
        private int _lost;

        public DelayRelay(int serverPort, TimeSpan delay, int lossPercent, int seed)
        {
            _serverAddress = new IPEndPoint(IPAddress.Loopback, serverPort);
            _delay = (long)(delay.TotalSeconds * Stopwatch.Frequency);
            Forward(_client, _server, new Random(seed), lossPercent, fromClient: true);
            Forward(_server, _client, new Random(~seed), lossPercent, fromClient: false);
        }

        public int Port => ((IPEndPoint)_client.LocalEndPoint!).Port;
        public int Lost => _lost;

        private static Socket Bind()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }

        private void Forward(Socket from, Socket to, Random random, int lossPercent, bool fromClient)
        {
            var queue = new BlockingCollection<(long Due, byte[] Packet)>();
            Run(() =>
            {
                var buffer = new byte[65536];
                while (true)
                {
                    EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                    var length = from.ReceiveFrom(buffer, ref sender);
                    if (fromClient)
                        _clientAddress = sender;
                    if (random.Next(100) < lossPercent)
                        Interlocked.Increment(ref _lost);
                    else
                        queue.Add((Stopwatch.GetTimestamp() + _delay, buffer.AsSpan(0, length).ToArray()));
                }
            });
            Run(() =>
            {
                foreach (var (due, packet) in queue.GetConsumingEnumerable())
                {
                    while (Stopwatch.GetTimestamp() < due)
                        Thread.Sleep(1);
                    if ((fromClient ? _serverAddress : _clientAddress) is { } target)
                        to.SendTo(packet, target);
                }
            });
        }

        private static void Run(Action loop) => new Thread(() =>
        {
            try
            {
                loop();
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }) { IsBackground = true }.Start();

        public void Dispose()
        {
            _client.Dispose();
            _server.Dispose();
        }
    }
}
