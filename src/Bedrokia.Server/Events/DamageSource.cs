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

using Bedrokia.Server.Entities;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Events;

/// <summary>
/// Broad cause category for damage dealt to entities and players.
/// </summary>
public enum DamageCause
{
    EntityAttack,
    PlayerAttack,
    Fall,
    Void,
    Starvation,
    Fire,
    Lava,
    Drowning,
    Suffocation,
    Explosion,
    Magic,
    Projectile,
    Custom,
    /// <summary>A block that hurts who touches it: cactus, sweet berry bush.</summary>
    Contact,
    Freezing,
}

/// <summary>
/// Describes what caused damage to an entity or player.
/// </summary>
public sealed record DamageSource(DamageCause Cause, object? Attacker = null, string? Description = null)
{
    /// <summary>Returns the attacking player if the damage was inflicted by a player.</summary>
    public BedrockConnection? AttackingPlayer => Attacker as BedrockConnection;

    /// <summary>Returns the attacking mob if the damage was inflicted by a mob.</summary>
    public Mob? AttackingMob => Attacker as Mob;

    public static DamageSource EntityAttack(Mob mob) => new(DamageCause.EntityAttack, mob, $"Attacked by {mob.Kind.Id}");
    public static DamageSource PlayerAttack(BedrockConnection player) => new(DamageCause.PlayerAttack, player, $"Attacked by {player.Name}");
    public static DamageSource Fall(float distance = 0) => new(DamageCause.Fall, null, $"Fell from {distance:0.#} blocks");
    public static DamageSource Void() => new(DamageCause.Void, null, "Fell into the void");
    public static DamageSource Starvation() => new(DamageCause.Starvation, null, "Starved to death");
    public static DamageSource Fire() => new(DamageCause.Fire, null, "Burned");
    public static DamageSource Lava() => new(DamageCause.Lava, null, "Tried to swim in lava");
    public static DamageSource Drowning() => new(DamageCause.Drowning, null, "Drowned");
    public static DamageSource Explosion() => new(DamageCause.Explosion, null, "Blown up");
    public static DamageSource Magic(string description = "Killed by magic") => new(DamageCause.Magic, null, description);
    public static DamageSource Poison() => new(DamageCause.Magic, null, "Killed by poison");
    public static DamageSource Wither() => new(DamageCause.Magic, null, "Withered away");
    public static DamageSource Projectile(object? shooter = null) => new(DamageCause.Projectile, shooter, "Hit by projectile");
    public static DamageSource Suffocation() => new(DamageCause.Suffocation, null, "Suffocated in a wall");
    public static DamageSource Cactus() => new(DamageCause.Contact, null, "Pricked to death");
    public static DamageSource SweetBerryBush() => new(DamageCause.Contact, null, "Poked to death by a sweet berry bush");
    public static DamageSource Freezing() => new(DamageCause.Freezing, null, "Froze to death");
    /// <summary>Hot blocks count as fire: Fire Resistance and Fire Protection stop them.</summary>
    public static DamageSource Magma() => new(DamageCause.Fire, null, "Walked on magma");
    public static DamageSource Campfire() => new(DamageCause.Fire, null, "Walked into a campfire");
    public static DamageSource Custom(string name = "custom") => new(DamageCause.Custom, null, name);
}
