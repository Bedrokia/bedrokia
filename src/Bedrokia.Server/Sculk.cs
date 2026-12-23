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
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>
/// Sculk: sensors that feel vibrations around them, shriekers that call the warden, catalysts that spread it where mobs
/// die. Ranges, times and frequencies from the Minecraft wiki.
/// </summary>
/// <remarks>
/// ponytail: the vibrations felt are steps, and blocks placed and broken by players; the particle that flies to the
/// sensor is not sent (its data is not documented).
/// </remarks>
public sealed partial class BedrokiaServer
{
    private readonly Dictionary<BedrockConnection, (float X, float Y, float Z)> _lastSteps = [];

    // Steps are looked at four times a second, and only when sculk is loaded.
    private void FeelSteps()
    {
        foreach (var gone in _lastSteps.Keys.Where(p => !p.IsInGame).ToList())
            _lastSteps.Remove(gone);
        foreach (var player in _players)
        {
            if (!player.IsInGame || player.Dead || player.GameMode == GameMode.Spectator)
                continue;
            var (px, py, pz) = player.Position;
            var moved = _lastSteps.TryGetValue(player, out var last) && Math.Abs(px - last.X) + Math.Abs(py - last.Y) + Math.Abs(pz - last.Z) > 0.3f;
            _lastSteps[player] = (px, py, pz);
            int x = (int)Math.Floor(px), y = (int)Math.Floor(py - BedrockConnection.EyeHeight - 0.1f), z = (int)Math.Floor(pz);
            if (!moved || player.Sneaking || player.World.GetBlock(x, y, z) is not { } ground || !BlockPhysics.IsSolid(ground))
                continue;
            if (ground.Name == "minecraft:sculk_shrieker")
                Shriek(player.World, x, y, z, player);
            if (!ground.Name.EndsWith("_wool") && !ground.Name.EndsWith("_carpet"))
                Vibrate(player.World, x, y, z, 1, "step", player);
        }
    }

    /// <summary>Something shook at (x, y, z): the sensors around feel it (<paramref name="frequency"/> 1 to 15).</summary>
    internal void Vibrate(World world, int x, int y, int z, int frequency, string type, BedrockConnection? player = null)
    {
        if (_followed.Count == 0)
            return;
        foreach (var at in _followed.ToArray())
        {
            if (at.World != world || (at.X, at.Y, at.Z) == (x, y, z) || Math.Abs(at.X - x) > 16 || Math.Abs(at.Y - y) > 16 || Math.Abs(at.Z - z) > 16
                || world.GetBlock(at.X, at.Y, at.Z) is not { } sensor || !sensor.Name.EndsWith("sculk_sensor") || State(sensor, "sculk_sensor_phase") != 0)
                continue;
            var calibrated = sensor.Name == "minecraft:calibrated_sculk_sensor";
            int dx = at.X - x, dy = at.Y - y, dz = at.Z - z, range = calibrated ? 16 : 8;
            var distance = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (distance > range || Muffled(world, x, y, z, dx, dy, dz)
                || calibrated && Redstone.PowerAt(world, at.X, at.Y, at.Z) is > 0 and var tuned && tuned != frequency) // ponytail: power from any side
                continue;
            if (Events.HasSculkVibration)
            {
                var ev = new SculkVibrationEvent(new BlockPos(at.X, at.Y, at.Z), (ulong)(player?.EntityId ?? 0), type, distance);
                if (!Events.OnSculkVibration(ev))
                    continue;
                distance = ev.Distance;
            }
            var power = Math.Clamp(15 - (int)(15 / (float)range * distance), 1, 15);
            After(world, at.X, at.Y, at.Z, Math.Max(1, (int)distance), () => Sense(world, at.X, at.Y, at.Z, sensor, power, calibrated ? 10 : 30, player)); // a block a tick
        }
    }

    // Wool on the way stops a vibration.
    private static bool Muffled(World world, int x, int y, int z, int dx, int dy, int dz)
    {
        var steps = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz)));
        for (var i = 1; i < steps; i++)
            if (world.GetBlock(x + (int)Math.Round((double)dx * i / steps), y + (int)Math.Round((double)dy * i / steps), z + (int)Math.Round((double)dz * i / steps))
                    ?.Name.EndsWith("_wool") == true)
                return true;
        return false;
    }

    private void Sense(World world, int x, int y, int z, BlockType sensor, int power, int ticks, BedrockConnection? player)
    {
        if (world.GetBlock(x, y, z) != sensor)
            return;
        SetBlockAndUpdate(x, y, z, sensor.WithState("sculk_sensor_phase", 1), world);
        world.Redstone?.Emit(x, y, z, power);
        PlaySound("power.on.sculk_sensor", x + 0.5, y + 0.5, z + 0.5, world);
        if (player is not null)
            foreach (var at in _followed.ToArray())
                if (at.World == world && Math.Abs(at.X - x) <= 8 && Math.Abs(at.Y - y) <= 8 && Math.Abs(at.Z - z) <= 8
                    && world.GetBlock(at.X, at.Y, at.Z)?.Name == "minecraft:sculk_shrieker")
                    Shriek(world, at.X, at.Y, at.Z, player);
        void Phase(int phase)
        {
            if (world.GetBlock(x, y, z) is not { } now || now.Name != sensor.Name)
                return;
            world.Redstone?.Emit(x, y, z, 0);
            SetBlockAndUpdate(x, y, z, now.WithState("sculk_sensor_phase", phase), world);
        }
        After(world, x, y, z, ticks, () =>
        {
            Phase(2); // it rests half a second
            PlaySound("power.off.sculk_sensor", x + 0.5, y + 0.5, z + 0.5, world);
            After(world, x, y, z, 10, () => Phase(0));
        });
    }

    // --- Shriekers: the fourth warning brings the warden; one warning less every 10 minutes ---

    private readonly Dictionary<string, (int Level, long At)> _wardenWarnings = [];

    private void Shriek(World world, int x, int y, int z, BedrockConnection player)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:sculk_shrieker" } shrieker || State(shrieker, "active") == 1
            || player.GameMode is GameMode.Creative or GameMode.Spectator)
            return;
        var summons = State(shrieker, "can_summon") == 1;
        var (level, since) = _wardenWarnings.GetValueOrDefault(player.Name);
        level = Math.Max(0, level - (int)((CurrentTick - since) / 12000));
        if (summons && (level == 0 || CurrentTick - since >= 200)) // 10 seconds between two warnings
            level++;
        if (Events.HasSculkShriek)
        {
            var ev = new SculkShriekEvent(player, new BlockPos(x, y, z), level);
            if (!Events.OnSculkShriek(ev))
                return;
            level = ev.WarningLevel;
        }
        SetBlockAndUpdate(x, y, z, shrieker.WithState("active", 1), world);
        PlaySound("shriek.sculk_shrieker", x + 0.5, y + 0.5, z + 0.5, world, 2);
        if (summons)
            _wardenWarnings[player.Name] = (level >= 4 ? 0 : level, CurrentTick);
        Schedule(90, () =>
        {
            if (world.GetBlock(x, y, z) is not { Name: "minecraft:sculk_shrieker" } now)
                return;
            SetBlockAndUpdate(x, y, z, now.WithState("active", 0), world);
            if (!summons)
                return;
            foreach (var near in _players)
                if (near.IsInGame && !near.Dead && near.World == world && near.GameMode is not (GameMode.Creative or GameMode.Spectator)
                    && near.Position is var (px, py, pz) && (px - x) * (px - x) + (py - y) * (py - y) + (pz - z) * (pz - z) < 40 * 40)
                    near.AddEffect(new EffectInstance(EffectType.Darkness, 0, 260));
            if (level >= 4 && !Mobs.All.Any(m => !m.Dead && m.World == world && m.Kind == MobKind.Warden && Math.Abs(m.X - x) < 24 && Math.Abs(m.Y - y) < 24 && Math.Abs(m.Z - z) < 24))
                SummonWarden(world, x, y, z);
        });
    }

    private void SummonWarden(World world, int x, int y, int z)
    {
        for (var i = 0; i < 20; i++)
        {
            int wx = x + _blockRandom.Next(-5, 6), wz = z + _blockRandom.Next(-5, 6);
            for (var wy = y + 6; wy >= y - 6; wy--)
                if (BlockPhysics.IsSolid(world.GetBlock(wx, wy - 1, wz)) && Enumerable.Range(0, 3).All(up => world.GetBlock(wx, wy + up, wz) is { } b && !BlockPhysics.IsSolid(b)))
                {
                    Mobs.Spawn(MobKind.Warden, wx + 0.5, wy, wz + 0.5, world);
                    return;
                }
        }
    }

    // --- Catalysts: a mob that dies within 8 blocks gives its experience to the sculk ---

    /// <summary>A mob died at (x, y, z); true when a catalyst took its experience.</summary>
    internal bool FeedCatalyst(World world, double x, double y, double z, int experience)
    {
        if (experience <= 0 || _followed.Count == 0)
            return false;
        foreach (var (w, cx, cy, cz) in _followed)
        {
            if (w != world || (cx + 0.5 - x) * (cx + 0.5 - x) + (cy + 0.5 - y) * (cy + 0.5 - y) + (cz + 0.5 - z) * (cz + 0.5 - z) > 8 * 8
                || world.GetBlock(cx, cy, cz) is not { Name: "minecraft:sculk_catalyst" } catalyst)
                continue;
            SetBlockAndUpdate(cx, cy, cz, catalyst.WithState("bloom", 1), world);
            PlaySound("bloom.sculk_catalyst", cx + 0.5, cy + 0.5, cz + 0.5, world);
            Schedule(8, () =>
            {
                if (world.GetBlock(cx, cy, cz) is { Name: "minecraft:sculk_catalyst" } now)
                    SetBlockAndUpdate(cx, cy, cz, now.WithState("bloom", 0), world);
            });
            SpreadSculk(world, (int)Math.Floor(x), (int)Math.Floor(y - 0.5), (int)Math.Floor(z), experience, (cx, cy, cz));
            return true;
        }
        return false;
    }

    // ponytail: the whole charge spreads at once from where the mob died, vanilla lets it crawl.
    private void SpreadSculk(World world, int x, int y, int z, int charge, (int X, int Y, int Z) catalyst)
    {
        var sculk = Blocks.ByName("sculk")!;
        var queue = new Queue<(int X, int Y, int Z)>();
        var seen = new HashSet<(int, int, int)> { (x, y, z) };
        queue.Enqueue((x, y, z));
        while (charge > 0 && queue.Count > 0 && seen.Count < 2000)
        {
            var (sx, sy, sz) = queue.Dequeue();
            var name = Short(world.GetBlock(sx, sy, sz));
            var open = Enumerable.Range(0, 6).Any(f => BedrockConnection.FaceOffset(f) is var o && !BlockPhysics.IsSolid(world.GetBlock(sx + o.X, sy + o.Y, sz + o.Z)));
            if (name != "sculk" && !(SculkTakes(name) && open))
            {
                if ((sx, sy, sz) != (x, y, z))
                    continue; // it crawls from block to block
            }
            else if (name != "sculk")
            {
                if (Events.HasBlockSpread && !Events.OnBlockSpread(new BlockSpreadEvent(new BlockPos(catalyst.X, catalyst.Y, catalyst.Z), new BlockPos(sx, sy, sz), sculk)))
                    continue;
                SetBlockAndUpdate(sx, sy, sz, sculk, world);
                charge--;
                // Away from the catalyst something may grow on it: a sensor, rarely a shrieker.
                var far = Math.Abs(sx - catalyst.X) + Math.Abs(sy - catalyst.Y) + Math.Abs(sz - catalyst.Z) > 4;
                if (far && charge >= 10 && world.GetBlock(sx, sy + 1, sz) is { IsAir: true } && _blockRandom.Next(10) == 0)
                {
                    SetBlockAndUpdate(sx, sy + 1, sz, _blockRandom.Next(11) == 0
                        ? Blocks.Get("sculk_shrieker", ("active", 0), ("can_summon", 0)) : Blocks.Get("sculk_sensor", ("sculk_sensor_phase", 0)), world);
                    charge -= 10;
                }
            }
            for (var dx = -1; dx <= 1; dx++)
            for (var dy = -1; dy <= 1; dy++)
            for (var dz = -1; dz <= 1; dz++)
                if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) is 1 or 2 && seen.Add((sx + dx, sy + dy, sz + dz)))
                    queue.Enqueue((sx + dx, sy + dy, sz + dz));
        }
        // Veins on the ground at the edge of the patch.
        for (var i = 0; i < 8 && queue.Count > 0; i++)
            if (queue.Dequeue() is var (vx, vy, vz) && SculkTakes(Short(world.GetBlock(vx, vy, vz))) && world.GetBlock(vx, vy + 1, vz) is { IsAir: true })
                SetBlockAndUpdate(vx, vy + 1, vz, Blocks.Get("sculk_vein", ("multi_face_direction_bits", 1)), world);
        PlaySound("spread.sculk", x + 0.5, y + 0.5, z + 0.5, world);
    }

    private static bool SculkTakes(string name) => MossReplaces(name) || name is "sand" or "red_sand" or "gravel" or "clay" or "calcite" or "smooth_basalt"
        or "dripstone_block" or "netherrack" or "crimson_nylium" or "warped_nylium" or "soul_sand" or "soul_soil" or "basalt" or "end_stone"
        or "red_sandstone" or "sandstone" or "hardened_clay" || name.EndsWith("_terracotta") && !name.EndsWith("glazed_terracotta");
}
