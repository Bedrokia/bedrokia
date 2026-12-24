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

using Bedrokia.Server.Core;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    /// <summary>The mob it fights (golem, wolf, zombie...), and the ticks left before it gives up.</summary>
    internal Mob? Foe;
    internal int FoeTicks;

    /// <summary>The player a tamed wolf defends. Taming sets it; a wolf without one is wild.</summary>
    internal BedrockConnection? Master;
}

// Mobs fighting mobs: golems against monsters, wolves against skeletons and sheep, zombies against villagers and golems.
public sealed partial class MobManager
{
    private const int FoeRange = 16, SnowGolemRange = 10, FoeSearchTicks = 20, FoeMemoryTicks = 200;

    private static bool IsSkeleton(MobKind kind) => kind == MobKind.Skeleton || kind == MobKind.Stray || kind == MobKind.Bogged
        || kind == MobKind.Parched || kind == MobKind.WitherSkeleton;

    private static bool IsZombie(MobKind kind) => kind == MobKind.Zombie || kind == MobKind.Husk || kind == MobKind.Drowned || kind == MobKind.ZombieVillager;

    private static bool Hunts(MobKind kind) => kind == MobKind.IronGolem || kind == MobKind.SnowGolem || kind == MobKind.Wolf || IsZombie(kind);

    private static bool IsPrey(Mob mob, MobKind prey)
    {
        if (mob.Kind == MobKind.IronGolem)
            return prey.Hostile && prey != MobKind.Creeper;
        if (mob.Kind == MobKind.SnowGolem)
            return prey.Hostile;
        if (mob.Kind == MobKind.Wolf)
            return IsSkeleton(prey) || !mob.Tamed && mob.Master is null && (prey == MobKind.Sheep || prey == MobKind.Rabbit || prey == MobKind.Fox);
        return IsZombie(mob.Kind) && (prey == MobKind.Villager || prey == MobKind.WanderingTrader || prey == MobKind.IronGolem || prey == MobKind.SnowGolem);
    }

    // ponytail: only melee mobs answer another mob; skeletons and pillagers aim at players only (ShootArrow takes a player).
    private static bool HitsBack(MobKind kind) => kind.Damage > 0 && (kind.Hostile || kind.Neutral) && kind.Movement != MobMovement.Fly
        && kind != MobKind.Breeze && kind != MobKind.Creaking && kind != MobKind.Pillager && (!IsSkeleton(kind) || kind == MobKind.WitherSkeleton);

    /// <summary>Fights another mob for this tick; false when it has none to fight.</summary>
    private bool FightMob(Mob mob, double speed, long tick)
    {
        if ((tick + mob.EntityId) % FoeSearchTicks == 0)
        {
            if (mob.Foe is { } old && !_mobs.Contains(old))
                mob.Foe = null;
            if (mob.Foe is null && Hunts(mob.Kind) && !(mob.Baby && mob.Kind == MobKind.Wolf) && FindFoe(mob) is { } found)
                SetFoe(mob, found);
        }
        if (mob.Foe is not { } foe)
            return false;
        if (foe.Dead || foe.World != mob.World || --mob.FoeTicks <= 0 || Distance2(mob, foe.X, foe.Z) > 32 * 32)
        {
            mob.Foe = null;
            return false;
        }
        if (mob.ShownTarget != foe.EntityId)
        {
            mob.ShownTarget = foe.EntityId;
            Broadcast(mob, EntityPackets.SetTarget(mob.EntityId, foe.EntityId));
        }

        var distance = Math.Sqrt(Distance2(mob, foe.X, foe.Z));
        if (mob.Kind == MobKind.SnowGolem)
        {
            if (distance < SnowGolemRange && Sees(mob, foe))
            {
                Stop(mob, foe.X, foe.Z);
                if (mob.AttackCooldown == 0)
                {
                    mob.AttackCooldown = 20;
                    mob.FoeTicks = FoeMemoryTicks;
                    ThrowSnowball(mob, foe);
                }
                return true;
            }
        }
        else if (distance < 1.2 + (mob.Width + foe.Width) / 2 && Math.Abs(foe.Y - mob.Y) < 2)
        {
            if (mob.AttackCooldown == 0)
            {
                mob.AttackCooldown = MeleeCooldown(mob);
                mob.FoeTicks = FoeMemoryTicks;
                Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventAttack));
                HitMob(mob, foe);
            }
            Stop(mob, foe.X, foe.Z);
            return true;
        }
        MoveTowards(mob, foe.X, foe.Y, foe.Z, speed, pathfind: true);
        return true;
    }

    private Mob? FindFoe(Mob mob)
    {
        var range = mob.Kind == MobKind.SnowGolem ? SnowGolemRange : FoeRange;
        Mob? best = null;
        double nearest = range * range;
        foreach (var other in _mobs)
        {
            if (other.Dead || other.World != mob.World || !IsPrey(mob, other.Kind) || Math.Abs(other.Y - mob.Y) > 8)
                continue;
            var d = Distance2(mob, other.X, other.Z);
            if (d < nearest && Sees(mob, other))
                (best, nearest) = (other, d);
        }
        return best;
    }

    private static bool Sees(Mob mob, Mob other) => LineOfSight(mob, other.X, other.Y + other.Height * 0.85, other.Z);

    private void SetFoe(Mob mob, Mob foe)
    {
        if (server.Events.HasMobTarget)
        {
            var ev = new MobTargetEvent((ulong)mob.EntityId, mob.Kind.Id, (ulong)foe.EntityId);
            if (!server.Events.OnMobTarget(ev))
                return;
            if (ev.TargetEntityId != (ulong)foe.EntityId)
            {
                if (Find((long)ev.TargetEntityId) is not { } chosen)
                    return;
                foe = chosen;
            }
        }
        mob.Foe = foe;
        mob.FoeTicks = FoeMemoryTicks;
    }

    private void HitMob(Mob mob, Mob foe)
    {
        // An iron golem hits for 7 to 21 and throws its victim up.
        var damage = mob.Kind == MobKind.IronGolem ? 7 + _random.Next(15) : mob.Kind.Damage;
        if (server.Events.HasMobAttack)
        {
            var ev = new MobAttackEvent((ulong)mob.EntityId, mob.Kind.Id, (ulong)foe.EntityId, damage);
            if (!server.Events.OnMobAttack(ev))
                return;
            damage = ev.Damage;
        }
        if (!Damage(foe, damage, (mob.X, mob.Z), source: DamageSource.EntityAttack(mob)))
            return;
        if (mob.Kind == MobKind.Frostbite)
            AddEffect(foe, new EffectInstance(EffectType.Freezing, 0, FrostbiteSeconds * 20));
        if (mob.Kind == MobKind.IronGolem)
        {
            foe.Vy += 0.4;
            server.PlaySound("mob.irongolem.throw", mob.X, mob.Y, mob.Z, mob.World);
        }
    }

    private void ThrowSnowball(Mob mob, Mob foe)
    {
        var from = new System.Numerics.Vector3((float)mob.X, (float)(mob.Y + mob.Height * 0.85), (float)mob.Z);
        float dx = (float)foe.X - from.X, dz = (float)foe.Z - from.Z;
        var dy = (float)(foe.Y + foe.Height * 0.6) - from.Y;
        var direction = System.Numerics.Vector3.Normalize(new(dx, dy + MathF.Sqrt(dx * dx + dz * dz) * 0.1f, dz));
        direction += new System.Numerics.Vector3(Gaussian(), Gaussian(), Gaussian()) * 0.05f;
        server.Projectiles.Shoot(mob, ProjectileManager.Snowball, from + direction * 0.5f, direction * 1.5f, 0);
        server.PlaySound("mob.snowgolem.shoot", mob.X, mob.Y, mob.Z, mob.World);
    }

    // A mob was hit: it turns on the mob that did it, or its attacker's wolves join in.
    private void Provoke(Mob victim, DamageSource source)
    {
        if (source.AttackingMob is { } attacker && attacker != victim && !attacker.Dead && !victim.Dead && HitsBack(victim.Kind))
            SetFoe(victim, attacker);
        else if (source.AttackingPlayer is { } player && !victim.Dead && victim.Master != player && victim.Kind != MobKind.Creeper && victim.Kind != MobKind.Ghast)
            foreach (var wolf in WolvesOf(player))
                SetFoe(wolf, victim);
    }

    /// <summary>A player was hurt: their wolves attack who did it (not creepers nor ghasts).</summary>
    internal void DefendMaster(BedrockConnection master, DamageSource source)
    {
        if (source.AttackingMob is { Dead: false } mob && mob.Master != master && mob.Kind != MobKind.Creeper && mob.Kind != MobKind.Ghast)
            foreach (var wolf in WolvesOf(master))
                SetFoe(wolf, mob);
        else if (source.AttackingPlayer is { } player && player != master)
            foreach (var wolf in WolvesOf(master))
                (wolf.AngryAt, wolf.AngerTicks) = (player, AngerTicks);
    }

    private List<Mob> WolvesOf(BedrockConnection master) =>
        _mobs.Where(m => m.Master == master && m.Kind == MobKind.Wolf && !m.Sitting && !m.Dead && !m.Baby && m.World == master.World && Distance2(m, master) < FoeRange * FoeRange).ToList();
}
