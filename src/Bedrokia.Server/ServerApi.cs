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


using System.Security.Cryptography;
using System.Text.Json;
using Bedrokia.Protocol;
using Bedrokia.Protocol.Login;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>For plugins: particles, lightning, and players without a client.</summary>
public sealed partial class BedrokiaServer
{
    /// <summary>Shows a particle effect (e.g. "minecraft:heart_particle", "minecraft:villager_happy",
    /// "minecraft:basic_flame_particle", "minecraft:endrod") to every player of <paramref name="world"/> (the overworld by default).</summary>
    public void SpawnParticle(string name, float x, float y, float z, Game.World? world = null) =>
        BroadcastIn(world ?? World, new BedrockWriter().VarUInt32(118).Byte((byte)(world ?? World).Dimension).VarInt64(-1).Vec3(x, y, z).String(name).Bool(false).ToArray());

    /// <summary>
    /// Plays a sound (e.g. "random.pop", "random.totem", "ambient.weather.thunder", "random.orb") at a position for
    /// the players of <paramref name="world"/> (the overworld by default). PlaySound layout from gophertunnel (MIT).
    /// </summary>
    public void PlaySound(string name, double x, double y, double z, Game.World? world = null, float volume = 1, float pitch = 1) =>
        BroadcastIn(world ?? World, SoundPacket(name, x, y, z, volume, pitch));

    /// <summary>Makes a custom block a furnace cooking <paramref name="speed"/> times as fast (see <see cref="Game.BlockEntity.RegisterFurnace"/>).</summary>
    public void RegisterFurnace(string blockId, float speed) => Game.BlockEntity.RegisterFurnace(blockId, speed);

    /// <summary>
    /// Makes the clients know a resource pack entity (e.g. "antafac:statue") so plugins can spawn it
    /// (<see cref="NpcManager.SpawnEntity"/>). Call it when the plugin loads: the clients learn the list when they join.
    /// </summary>
    public void RegisterEntity(string identifier) => ActorIdentifiers.Register(identifier);

    /// <summary>Makes an item throwable as a custom entity (see <see cref="ThrowableType"/>).</summary>
    public void RegisterThrowable(string itemId, ThrowableType type) => ProjectileManager.RegisterThrowable(itemId, type);

    internal static byte[] SoundPacket(string name, double x, double y, double z, float volume, float pitch) =>
        new BedrockWriter().VarUInt32(86).String(name).BlockPos((int)(x * 8), (int)(y * 8), (int)(z * 8)) // position in 1/8 blocks
            .Float32(volume).Float32(pitch).VarInt32(0).Bool(false).Bool(false).Bool(false) // no loop, no handle
            .Bool(false).Bool(false).ToArray(); // no start delay, not attached to an entity (1.26.70)

    /// <summary>A lightning bolt (visual and thunder, sets nothing on fire) that hurts mobs and players within 3 blocks.</summary>
    public void StrikeLightning(double x, double y, double z, Game.World? world = null)
    {
        world ??= World;
        if (NearestRod(world, x, y, z) is var (rodX, rodY, rodZ))
            (x, y, z) = (rodX + 0.5, rodY + 1, rodZ + 0.5);
        if (Events.HasLightningStrike)
        {
            var ev = new LightningStrikeEvent("api", 0, new System.Numerics.Vector3((float)x, (float)y, (float)z), fire: false);
            if (!Events.OnLightningStrike(ev))
                return;
            (x, y, z) = (ev.Position.X, ev.Position.Y, ev.Position.Z);
        }
        StruckByLightning(world, (int)Math.Floor(x), (int)Math.Floor(y - 0.01), (int)Math.Floor(z));
        var id = NextEntityId();
        BroadcastIn(world, EntityPackets.AddActor(id, "minecraft:lightning_bolt", x, y, z, 0, 1, 1, 0, 0, 0, 0));
        Schedule(20, () => BroadcastIn(world, Packets.RemoveActor(id)));
        foreach (var player in _players.Where(p => p.IsInGame && p.World == world))
        {
            var (px, py, pz) = player.Position;
            if (Math.Abs(px - x) < 3 && Math.Abs(py - Network.BedrockConnection.EyeHeight - y) < 4 && Math.Abs(pz - z) < 3)
                player.Damage(5, x, z, source: DamageSource.Custom("lightning"));
        }
        foreach (var mob in Mobs.All.ToList())
            if (mob.World == world && Math.Abs(mob.X - x) < 3 && Math.Abs(mob.Y - y) < 4 && Math.Abs(mob.Z - z) < 3)
                Mobs.Damage(mob, 5, (x, z), source: DamageSource.Custom("lightning"));
    }

    /// <summary>
    /// Adds a player without a client: in the player list and the world, saved like the others, with the same events.
    /// It joins once its chunks are there. <see cref="BedrockConnection.Disconnect"/> removes it. It does nothing by itself:
    /// the caller moves it, respawns it... with <see cref="BedrockConnection.ReceiveFake"/>. Game thread only.
    /// </summary>
    /// <param name="uuid">Identifies its save: the same one gives back its place and inventory.</param>
    /// <param name="skin">See <see cref="PlayerPackets.CustomSkin"/>.</param>
    /// <param name="received">Every packet the server sends it, id included. May run on a worker thread: only store what is needed.</param>
    /// <returns>The player, or null when the server is full or a plugin refused the login.</returns>
    /// <exception cref="InvalidOperationException">That player is already online.</exception>
    public BedrockConnection? AddFakePlayer(Guid uuid, string name, string xuid, byte[] skin, Action<byte[]>? received = null)
    {
        if (_players.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || p.Identity?.Uuid == uuid
                || xuid.Length > 0 && p.Identity?.Xuid == xuid))
            throw new InvalidOperationException($"{name} is already online."); // a login would kick them
        BedrockConnection player = null!;
        player = new BedrockConnection(this, new FakeTransport(received, reason => RunOnMainThread(() => OnConnectionClosed(player, reason))),
            Interlocked.Increment(ref _nextEntityId));
        _connections.Add(player);
        return player.LogInFake(new PlayerIdentity(name, xuid, uuid, ECDsa.Create(ECCurve.NamedCurves.nistP384), Authenticated: false,
            JsonSerializer.SerializeToElement(new { })), skin) ? player : null;
    }
}
