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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    /// <summary>Its potion effects, null while it has none.</summary>
    internal Dictionary<EffectType, EffectInstance>? Effects;

    internal int EffectLevel(EffectType type) => Effects?.GetValueOrDefault(type) is { } effect ? effect.Amplifier + 1 : 0;
}

// Potion effects on mobs, and the families enchantments look at.
// ponytail: no particles; strength, weakness and jump boost do nothing to mobs, effects are not saved.
public sealed partial class MobManager
{
    private static readonly HashSet<MobKind> Undead =
    [
        MobKind.Zombie, MobKind.Husk, MobKind.Drowned, MobKind.ZombieVillager, MobKind.Skeleton, MobKind.Stray, MobKind.Bogged, MobKind.Parched,
        MobKind.WitherSkeleton, MobKind.ZombiePigman, MobKind.Zoglin, MobKind.Phantom, MobKind.Wither, MobKind.SkeletonHorse, MobKind.ZombieHorse,
        MobKind.CamelHusk, MobKind.ZombieNautilus, MobKind.Frostbite,
    ];

    internal static bool IsUndead(MobKind kind) => Undead.Contains(kind);

    internal static bool IsArthropod(MobKind kind) =>
        kind == MobKind.Spider || kind == MobKind.CaveSpider || kind == MobKind.Silverfish || kind == MobKind.Endermite || kind == MobKind.Bee;

    internal static bool IsWet(Mob mob) => InWater(mob);

    /// <summary>Gives a potion effect to a mob; <paramref name="potency"/> weakens an instant one far from the splash.</summary>
    public void AddEffect(Mob mob, EffectInstance effect, float potency = 1, BedrockConnection? by = null)
    {
        if (mob.Dead || mob.Kind == MobKind.Wither || mob.Kind == MobKind.EnderDragon || mob.Kind == MobKind.EnderCrystal)
            return;
        var undead = IsUndead(mob.Kind);
        if (effect.IsInstant)
        {
            var heals = effect.Type == EffectType.InstantHealth != undead; // healing hurts the undead, harming heals them
            if (heals)
                mob.Health = Math.Min(mob.Kind.MaxHealth, mob.Health + (4 << effect.Amplifier) * potency);
            else
                Damage(mob, (6 << effect.Amplifier) * potency, null, by, source: DamageSource.Magic());
            return;
        }
        if (undead && effect.Type is EffectType.Poison or EffectType.Regeneration
            || effect.Type == EffectType.Poison && (IsArthropod(mob.Kind) && mob.Kind != MobKind.Bee || BallOf(mob) is not null)
            || effect.Type == EffectType.Freezing && (FreezeImmune(mob.Kind) || BallOf(mob) is not null))
            return;
        mob.Effects ??= [];
        if (mob.Effects.TryGetValue(effect.Type, out var old)
            && (old.Amplifier > effect.Amplifier || old.Amplifier == effect.Amplifier && old.DurationTicks >= effect.DurationTicks))
            return;
        mob.Effects[effect.Type] = effect.Clone();
    }

    private void TickEffects(Mob mob)
    {
        if (mob.Effects is null)
            return;
        foreach (var (type, effect) in mob.Effects.ToList())
        {
            var left = effect.DurationTicks--;
            switch (type)
            {
                case EffectType.Regeneration when left % Math.Max(1, 50 >> effect.Amplifier) == 0:
                    mob.Health = Math.Min(mob.Kind.MaxHealth, mob.Health + 1);
                    break;
                case EffectType.Poison when left % Math.Max(1, 25 >> effect.Amplifier) == 0 && mob.Health > 1:
                    Damage(mob, Math.Min(1, mob.Health - 1), null, source: DamageSource.Poison());
                    break;
                case EffectType.Wither when left % Math.Max(1, 40 >> effect.Amplifier) == 0:
                    Damage(mob, 1, null, source: DamageSource.Wither());
                    break;
            }
            if (mob.Dead)
                return;
            if (left <= 1)
                mob.Effects.Remove(type);
        }
        if (mob.Effects.Count == 0)
            mob.Effects = null;
    }

    // Speed adds 20 % a level, Slowness takes 15 %; the cold takes up to half.
    private static double EffectSpeed(Mob mob) => (1 - 0.5 * mob.ColdTicks / FreezeTicks) * (mob.Effects is null ? 1
        : Math.Max(0, 1 + 0.2 * mob.EffectLevel(EffectType.Speed) - 0.15 * mob.EffectLevel(EffectType.Slowness)));

    // Resistance takes 20 % a level off, Fire Resistance all of fire and lava.
    private static float AfterEffects(Mob mob, float amount, DamageSource? source) => mob.Effects is null || source?.Cause == DamageCause.Void ? amount
        : source?.Cause is DamageCause.Fire or DamageCause.Lava && mob.EffectLevel(EffectType.FireResistance) > 0 ? 0
        : amount * Math.Max(0, 1 - 0.2f * mob.EffectLevel(EffectType.Resistance));

    /// <summary>Infested: one hit in ten lets a silverfish or two out.</summary>
    internal void Infest(World world, double x, double y, double z)
    {
        if (_random.Next(10) != 0)
            return;
        for (var i = _random.Next(1, 3); i > 0; i--)
            Spawn(MobKind.Silverfish, x, y, z, world);
    }

    /// <summary>
    /// What a dead mob or player's effects leave: a wind burst (Wind Charged), two slimes (Oozing).
    /// Weaving's cobwebs are left out: no event would let claims refuse them.
    /// </summary>
    internal void DeathEffects(World world, Vector3 at, bool windCharged, bool oozing, Mob? mob = null)
    {
        if (windCharged)
            server.Projectiles.WindBurst(world, at, 3, breeze: true, mob);
        for (var i = 0; oozing && i < 2; i++)
            if (Spawn(MobKind.Slime, at.X, at.Y, at.Z, world) is { } slime)
                SetSize(slime, 2);
    }
}
