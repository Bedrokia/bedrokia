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

using System.Numerics;
using Bedrokia.Protocol;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

/// <summary>One tier of spear. Delay, stages and cooldown are in ticks, the dismount speed in blocks per second.</summary>
internal sealed record Spear(float Multiplier, int Delay, int Engaged, int Tired, int Disengaged, float DismountSpeed, int Cooldown)
{
    private static readonly Dictionary<string, Spear> Tiers = new()
    {
        ["minecraft:wooden_spear"] = new(0.7f, 15, 100, 100, 100, 14, 13),
        ["minecraft:golden_spear"] = new(0.7f, 14, 70, 100, 105, 13, 19),
        ["minecraft:stone_spear"] = new(0.82f, 14, 90, 90, 95, 13, 15),
        ["minecraft:copper_spear"] = new(0.82f, 13, 80, 85, 85, 12, 17),
        ["minecraft:iron_spear"] = new(0.95f, 12, 50, 85, 90, 11, 19),
        ["minecraft:diamond_spear"] = new(1.075f, 10, 60, 70, 70, 10, 21),
        ["minecraft:netherite_spear"] = new(1.2f, 8, 50, 60, 65, 9, 23),
    };

    public static Spear? Of(string? item) => item is null ? null : Tiers.GetValueOrDefault(item);

    /// <summary>Length of the whole charge, from the click to the end of the last stage.</summary>
    public int Length => Delay + Engaged + Tired + Disengaged;
}

/// <summary>Spears (charge attack, Lunge enchantment) and the hidden armour of 1.26.70.</summary>
/// <remarks>
/// ponytail: a charge hits targets where the server has them now, without the lag compensation of
/// <see cref="InReach"/>; use the position history there if players with ping miss.
/// </remarks>
public sealed partial class BedrockConnection
{
    private const byte EventKineticDamageDealt = 80; // gophertunnel packet/actor_event.go
    private const int SpeedSteps = 5, SpearContactTicks = 10;
    private const float SpearMinReach = 2, SpearMaxReach = 4, SpearMargin = 0.125f, SpearMinSpeed = 4.6f, SpearPushSpeed = 5.1f;
    private const float MaxSpearSpeed = 40; // blocks/s: bounds the damage

    private long? _spearSince; // spear lowered since this tick
    private (int Slot, string Item) _spearHeld;
    private readonly Dictionary<long, long> _spearHits = []; // target: tick of its last hit
    private long _lungeReadyAt;

    private void StartSpear(ItemStack held)
    {
        if (GameMode == GameMode.Spectator || Dead)
            return;
        // A click repeated while the button is held does not start again.
        if (_spearSince is { } since && _spearHeld == (Inventory.SelectedSlot, held.Type.Name) && _server.CurrentTick - since <= Spear.Of(held.Type.Name)!.Length)
            return;
        _spearSince = _server.CurrentTick;
        _spearHeld = (Inventory.SelectedSlot, held.Type.Name);
        _spearHits.Clear();
        PlaySpearSound("use", Position.X, Position.Y, Position.Z);
    }

    private void PlaySpearSound(string sound, double x, double y, double z) =>
        _server.PlaySound($"item.{(_spearHeld.Item == "minecraft:wooden_spear" ? "wooden_spear" : "spear")}.{sound}", x, y, z, World);

    // Every tick while the use button is held: whoever the point runs into is hit.
    private void TickSpear()
    {
        if (_spearSince is not { } since)
            return;
        if (Dead || GameMode == GameMode.Spectator || ScreenOpening || Inventory.SelectedSlot != _spearHeld.Slot
            || Inventory.Held?.Type.Name != _spearHeld.Item || Spear.Of(_spearHeld.Item) is not { } spear)
        {
            _spearSince = null;
            return;
        }
        var stage = _server.CurrentTick - since - spear.Delay;
        if (stage < 0 || stage >= spear.Engaged + spear.Tired + spear.Disengaged)
            return;
        var look = Look();
        if (StepsAlong(look) is not { } own)
            return;
        var ownSpeed = Speed(own);
        var push = ownSpeed >= SpearPushSpeed && stage < spear.Engaged + spear.Tired;
        var dismount = ownSpeed >= spear.DismountSpeed && stage < spear.Engaged;

        foreach (var mob in _server.Mobs.All.ToArray())
        {
            if (mob.World != World || mob.Dead || mob == Riding || mob.HurtTicks > 0
                || !SpearTouches(mob.EntityId, new((float)mob.X, (float)mob.Y, (float)mob.Z), mob.Width, mob.Height, look))
                continue;
            // A ridden mob moves with its rider; the others at their own velocity (blocks per tick).
            var steps = mob.Rider is { } rider ? rider.StepsAlong(look)
                : Enumerable.Repeat((float)(mob.Vx * look.X + (mob.OnGround ? 0 : mob.Vy) * look.Y + mob.Vz * look.Z), SpeedSteps).ToArray();
            if (!Charge(mob.EntityId, steps, mob.X, mob.Y, mob.Z))
                return;
        }
        foreach (var entity in _server.CustomEntities.All.ToArray())
        {
            if (entity.World != World || entity.Dead || entity.Rider == this
                || !SpearTouches(entity.EntityId, new((float)entity.X, (float)entity.Y, (float)entity.Z), entity.Width, entity.Height, look))
                continue;
            var step = (float)(entity.Vx * look.X + entity.Vz * look.Z);
            if (!Charge(entity.EntityId, Enumerable.Repeat(step, SpeedSteps).ToArray(), entity.X, entity.Y, entity.Z))
                return;
        }
        if (!_server.Config.Pvp)
            return;
        foreach (var victim in _server.Players.ToArray())
        {
            if (victim == this || !victim.IsInGame || victim.World != World || victim.Dead || victim.Vanished || victim._hurtTicks > 0
                || victim.GameMode is GameMode.Creative or GameMode.Spectator || !InReach(victim)
                || !SpearTouches(victim.EntityId, new(victim.Position.X, victim.Position.Y - EyeHeight, victim.Position.Z), 0.6f, 1.8f, look))
                continue;
            var health = victim.Health + victim.Absorption;
            var goesOn = Charge(victim.EntityId, victim.StepsAlong(look), victim.Position.X, victim.Position.Y, victim.Position.Z);
            if (dismount && victim.Riding is not null && victim.Health + victim.Absorption < health)
                _server.Vehicles.Dismount(victim);
            if (!goesOn)
                return;
        }

        // Hits one target when the two are closing in fast enough; false once the spear is broken.
        bool Charge(long target, float[]? steps, double x, double y, double z)
        {
            if (steps is null)
                return true; // it just teleported
            var speed = Speed(own.Zip(steps, (mine, its) => mine - its).ToArray());
            if (speed < SpearMinSpeed)
                return true;
            _spearHits[target] = _server.CurrentTick;
            PlaySpearSound("attack_hit", x, y, z);
            _server.BroadcastIn(World, EntityPackets.Event(EntityId, EventKineticDamageDealt));
            HitEntity(target, spear.Multiplier * speed, charge: true, push: push);
            return !Dead && Inventory.Held?.Type.Name == _spearHeld.Item; // thorns may kill, the wear may break it
        }
    }

    private Vector3 Look()
    {
        var yaw = Yaw * MathF.PI / 180;
        var pitch = Pitch * MathF.PI / 180;
        return new(-MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
    }

    // The point (2 to 4 blocks ahead of the eyes) is in the box, was not in the last 10 ticks, and no solid block is before it.
    private bool SpearTouches(long id, Vector3 feet, float width, float height, Vector3 look)
    {
        if (_spearHits.TryGetValue(id, out var last) && _server.CurrentTick - last < SpearContactTicks)
            return false;
        var eyes = new Vector3(Position.X, Position.Y, Position.Z);
        var half = width / 2 + SpearMargin;
        if (SegmentEntry(eyes, look, SpearMinReach, SpearMaxReach, feet - new Vector3(half, SpearMargin, half), feet + new Vector3(half, height + SpearMargin, half)) is not { } entry)
            return false;
        for (var d = 0f; d < entry; d += 0.1f)
        {
            var at = eyes + look * d;
            if (Entities.BlockPhysics.IsSolid(World.GetBlock((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y), (int)MathF.Floor(at.Z))))
                return false;
        }
        return true;
    }

    /// <summary>Where the part of a ray between two distances enters a box (distance from the origin), or null.</summary>
    internal static float? SegmentEntry(Vector3 origin, Vector3 direction, float from, float to, Vector3 min, Vector3 max)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(direction[axis]) < 1e-6f)
            {
                if (origin[axis] < min[axis] || origin[axis] > max[axis])
                    return null;
                continue;
            }
            var a = (min[axis] - origin[axis]) / direction[axis];
            var b = (max[axis] - origin[axis]) / direction[axis];
            from = MathF.Max(from, MathF.Min(a, b));
            to = MathF.Min(to, MathF.Max(a, b));
        }
        return from <= to ? from : null;
    }

    // The last moves of this player along a direction, one per tick; null just after a teleport. The current tick is
    // left out: some players have not recorded it yet.
    private float[]? StepsAlong(Vector3 look)
    {
        var steps = new float[SpeedSteps];
        for (var i = 0; i < SpeedSteps; i++)
        {
            if (StepAt(i) is not { } step)
                return null;
            steps[i] = Vector3.Dot(step, look);
        }
        return steps;
    }

    private Vector3? StepAt(int ago)
    {
        var tick = _server.CurrentTick + PositionHistoryTicks - 1 - ago;
        var to = _positionHistory[(int)(tick % PositionHistoryTicks)];
        var from = _positionHistory[(int)((tick - 1) % PositionHistoryTicks)];
        if (to == default || from == default)
            return null;
        var step = new Vector3(to.X - from.X, to.Y - from.Y, to.Z - from.Z);
        return step.Length() > 5 ? null : step; // more in one tick is a teleport
    }

    /// <summary>
    /// Speed (blocks/s) from the moves of the last ticks: the lower of their mean and their median, so that one long
    /// move (lag, a small teleport) never counts as speed.
    /// </summary>
    internal static float Speed(float[] steps)
    {
        var sorted = steps.Order().ToArray();
        return Math.Clamp(Math.Min(steps.Average(), sorted[sorted.Length / 2]) * BedrokiaServer.TicksPerSecond, 0, MaxSpearSpeed);
    }

    // Lunge: a jab, on a target or in the air, throws the player forward; once per cooldown of the spear.
    // ponytail: it is not known whether the client also moves itself. The motion sent replaces its speed instead of
    // adding to it, so the two should not add up.
    private void Lunge()
    {
        if (Inventory.Held is not { } held || Spear.Of(held.Type.Name) is not { } spear || _server.CurrentTick < _lungeReadyAt)
            return;
        var level = Math.Min(Enchanting.Level(held, "lunge"), 3);
        if (level <= 0 || Dead || Riding is not null || _gliding || _swimming || GameMode == GameMode.Spectator
            || GameMode != GameMode.Creative && Food < 7 || InWater)
            return;
        _lungeReadyAt = _server.CurrentTick + spear.Cooldown;
        var push = Look() * (0.458f * level);
        var motion = StepAt(0) ?? Vector3.Zero;
        SetMotion(motion.X + push.X, _onGround ? 0 : motion.Y, motion.Z + push.Z);
        _server.PlaySound($"item.enchant.lunge{level}", Position.X, Position.Y, Position.Z, World);
        for (var i = 0; i < level; i++)
            AddExhaustion(4); // one call takes one food point at most
        WearHeld(1);
    }

    // --- Hidden armour ---

    private const uint ToggleArmourVisibilityId = 364; // gophertunnel packet/id.go
    private const int ArmourShownTicks = 100; // 5 s after a hit
    private long _armourShownUntil;
    private bool _shownArmourHidden;

    /// <summary>The player's choice to hide its armour (the eye button of the inventory). It protects all the same.</summary>
    public bool HideArmour { get; set; }

    /// <summary>Whether the armour is hidden right now: a hit shows it for 5 seconds.</summary>
    public bool ArmourHidden => _server.Config.HideArmourButton && HideArmour && _server.CurrentTick >= _armourShownUntil;

    private void OnToggleArmourVisibility(ref BedrockReader reader) => HideArmour = reader.Bool();

    private void ShowArmourAfterHit() => _armourShownUntil = _server.CurrentTick + ArmourShownTicks;

    // Every tick: everyone, the player included, is told when it changes.
    private void SyncArmourVisibility()
    {
        if (ArmourHidden == _shownArmourHidden)
            return;
        _shownArmourHidden = ArmourHidden;
        _server.BroadcastIn(World, DataPacket());
    }
}
