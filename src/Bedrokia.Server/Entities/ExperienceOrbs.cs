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
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

/// <summary>Experience lying in the world, worth <see cref="Points"/>.</summary>
public sealed class ExperienceOrb(long entityId, int points, double x, double y, double z, long spawnTick)
{
    public long EntityId { get; } = entityId;
    public int Points { get; internal set; } = points;
    public double X { get; internal set; } = x;
    public double Y { get; internal set; } = y;
    public double Z { get; internal set; } = z;
    public long SpawnTick { get; } = spawnTick;
    internal double Vx, Vy, Vz;
    internal bool OnGround;
    internal BedrockConnection? Target;
    internal (double X, double Y, double Z) Sent = (x, y, z);
}

/// <summary>
/// The experience orbs of a world, ported from Dragonfly (MIT) entity/experience_orb.go and experience_orb_behaviour.go:
/// they fall, fly to a player within 8 blocks and are gone after 5 minutes. Not saved, like items. Game thread only.
/// </summary>
public sealed class ExperienceOrbs(BedrokiaServer server, World world)
{
    private const double Gravity = 0.04, Drag = 0.02, GroundFriction = 0.6, Range = 8;
    private static readonly int[] Sizes = [2477, 1237, 617, 307, 149, 73, 37, 17, 7, 3, 1];

    private readonly List<ExperienceOrb> _orbs = [];

    public IReadOnlyList<ExperienceOrb> All => _orbs;

    /// <summary>Drops <paramref name="points"/> at a position, split into orbs of the vanilla sizes.</summary>
    public void Drop(int points, double x, double y, double z)
    {
        while (points > 0)
        {
            var size = Sizes.First(s => points >= s);
            points -= size;
            var orb = new ExperienceOrb(server.NextEntityId(), size, x, y, z, server.CurrentTick)
            {
                Vx = (Random.Shared.NextDouble() * 0.2 - 0.1) * 2,
                Vy = Random.Shared.NextDouble() * 0.4,
                Vz = (Random.Shared.NextDouble() * 0.2 - 0.1) * 2,
            };
            _orbs.Add(orb);
            server.BroadcastIn(world, Packet(orb));
            server.BroadcastIn(world, EntityPackets.Motion(orb.EntityId, orb.Vx, orb.Vy, orb.Vz));
        }
    }

    public void Remove(ExperienceOrb orb)
    {
        if (_orbs.Remove(orb))
            server.BroadcastIn(world, Packets.RemoveActor(orb.EntityId));
    }

    /// <summary>Moves an orb at once, e.g. onto a player for a plugin's magnet.</summary>
    public void Teleport(ExperienceOrb orb, double x, double y, double z)
    {
        (orb.X, orb.Y, orb.Z, orb.OnGround) = (x, y, z, false);
        (orb.Vx, orb.Vy, orb.Vz) = (0, 0, 0);
    }

    internal static byte[] Packet(ExperienceOrb orb) => EntityPackets.AddActor(orb.EntityId, "minecraft:xp_orb", orb.X, orb.Y, orb.Z, 0, 1, 1, 0,
        0.25f, 0.25f, EntityPackets.FlagGravity | EntityPackets.FlagHasCollision, experience: orb.Points);

    internal void Tick()
    {
        if (_orbs.Count == 0)
            return;
        for (var i = _orbs.Count - 1; i >= 0; i--)
        {
            var orb = _orbs[i];
            if (server.CurrentTick - orb.SpawnTick > DroppedItems.DespawnTicks || orb.Y < Chunk.MinY - 64)
            {
                Remove(orb);
                continue;
            }
            int cx = (int)Math.Floor(orb.X) >> 4, cz = (int)Math.Floor(orb.Z) >> 4;
            if (world.LoadedChunk(cx, cz) is null)
                continue; // frozen in unloaded chunks
            if (orb.Target is { } old && !Follows(orb, old))
                orb.Target = null;
            if (orb.Target is null && (server.CurrentTick + orb.EntityId) % 20 == 0)
                orb.Target = server.Players.Where(p => Follows(orb, p)).MinBy(p => Distance(orb, p));
            if (orb.Target is { } target)
            {
                var (dx, dy, dz) = (target.Position.X - orb.X, target.Position.Y - BedrockConnection.EyeHeight / 2 - orb.Y, target.Position.Z - orb.Z);
                var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (length > 0.001)
                {
                    var pull = 0.2 * Math.Pow(1 - length / Range, 2) / length;
                    (orb.Vx, orb.Vy, orb.Vz) = (orb.Vx + dx * pull, orb.Vy + dy * pull, orb.Vz + dz * pull);
                }
                if (Touches(orb, target) && target.CollectExperience(orb.Points))
                {
                    Remove(orb);
                    continue;
                }
            }
            else if (orb.OnGround && orb is { Vx: 0, Vy: 0, Vz: 0 } && Collides(orb.X, orb.Y - 0.01, orb.Z) && orb.Sent == (orb.X, orb.Y, orb.Z))
                continue; // at rest
            Move(orb);
            if (server.CurrentTick % 2 == 0 && orb.Sent != (orb.X, orb.Y, orb.Z))
            {
                orb.Sent = (orb.X, orb.Y, orb.Z);
                server.BroadcastInChunk(world, cx, cz, EntityPackets.MoveAbsolute(orb.EntityId, orb.X, orb.Y, orb.Z, 0, 0, orb.OnGround));
                server.BroadcastInChunk(world, cx, cz, EntityPackets.Motion(orb.EntityId, orb.Vx, orb.Vy, orb.Vz));
            }
        }
        if (server.CurrentTick % 20 == 0)
            Merge();
    }

    private static double Distance(ExperienceOrb orb, BedrockConnection p)
    {
        var (dx, dy, dz) = (p.Position.X - orb.X, p.Position.Y - BedrockConnection.EyeHeight - orb.Y, p.Position.Z - orb.Z);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private bool Follows(ExperienceOrb orb, BedrockConnection p) =>
        p.IsInGame && !p.Dead && p.World == world && p.GameMode != Core.GameMode.Spectator && !p.Vanished && Distance(orb, p) <= Range;

    // The orb's 0.25 box against the player's 0.6 x 1.8 one.
    private static bool Touches(ExperienceOrb orb, BedrockConnection p)
    {
        var feet = p.Position.Y - BedrockConnection.EyeHeight;
        return Math.Abs(p.Position.X - orb.X) < 0.425 && Math.Abs(p.Position.Z - orb.Z) < 0.425 && orb.Y + 0.25 > feet && orb.Y < feet + 1.8;
    }

    private void Move(ExperienceOrb orb)
    {
        var friction = (1 - Drag) * (orb.OnGround ? GroundFriction : 1);
        (orb.Vx, orb.Vy, orb.Vz) = (orb.Vx * friction, orb.Vy * (1 - Drag) - Gravity, orb.Vz * friction);
        var y = orb.Y + orb.Vy;
        if (Collides(orb.X, y, orb.Z))
        {
            if (orb.Vy < 0 && !Collides(orb.X, Math.Floor(y) + 1, orb.Z))
                orb.Y = Math.Floor(y) + 1;
            orb.OnGround = orb.Vy < 0;
            orb.Vy = 0;
        }
        else
            (orb.Y, orb.OnGround) = (y, false);
        if (Collides(orb.X + orb.Vx, orb.Y, orb.Z)) orb.Vx = 0;
        orb.X += orb.Vx;
        if (Collides(orb.X, orb.Y, orb.Z + orb.Vz)) orb.Vz = 0;
        orb.Z += orb.Vz;
        if (Math.Abs(orb.Vx) < 0.001) orb.Vx = 0;
        if (Math.Abs(orb.Vz) < 0.001) orb.Vz = 0;
    }

    private bool Collides(double x, double y, double z) => DroppedItems.Collides(world, (float)x, (float)y, (float)z);

    // Orbs resting in the same block become one, so that a mob farm does not fill the world.
    // ponytail: the one left keeps the size it was shown with.
    private void Merge()
    {
        var first = new Dictionary<(int, int, int), ExperienceOrb>();
        foreach (var orb in _orbs.Where(o => o.OnGround && o.Target is null).ToList())
        {
            if (first.TryAdd(((int)Math.Floor(orb.X), (int)Math.Floor(orb.Y), (int)Math.Floor(orb.Z)), orb))
                continue;
            first[((int)Math.Floor(orb.X), (int)Math.Floor(orb.Y), (int)Math.Floor(orb.Z))].Points += orb.Points;
            Remove(orb);
        }
    }
}
