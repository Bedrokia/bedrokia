using System.Collections.Frozen;
using Bedrokia.Server.Core;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

/// <summary>What each kind does of its own: slimes hop and split, endermen teleport, spiders climb, pets are tamed and sit,
/// hits poison or starve, zombies drown into drowned. Values of Mojang's 1.26.70 samples unless noted.</summary>
public sealed partial class MobManager
{
    private const int DrownTicks = 600, ShakeTicks = 300; // 30 s with the head under water, then 15 s shaking

    /// <summary>The kind's own behaviour; true when it decided the move of this tick.</summary>
    private bool Behave(Mob mob, BedrockConnection? player, double distance, double speed, bool day)
    {
        if (mob.Owner is not null)
            mob.Master = OwnerOf(mob); // null while they are away
        if (mob.Sitting)
        {
            mob.Foe = null;
            ShowTarget(mob, null);
            Stop(mob, null, null);
            return true;
        }
        if (mob.Kind == MobKind.Slime || mob.Kind == MobKind.MagmaCube)
        {
            Hop(mob, Target(mob, player, distance, day));
            return true;
        }
        if (BallOf(mob) is not null)
            return true; // a ball: it only goes where it is pushed
        if (mob.Kind == MobKind.SulfurCube && mob.PanicTicks == 0 && mob.LeashHolder is null)
        {
            Hop(mob, null);
            return true;
        }
        if (mob.Kind == MobKind.Enderman)
            WatchStares(mob, player, distance, day);
        if (mob.Trader is { } trader && trader.TradingWith == mob || mob.AdmireTicks > 0)
        {
            Stop(mob, mob.Trader?.Position.X, mob.Trader?.Position.Z);
            return true;
        }
        if (mob.Kind == MobKind.CopperGolem)
        {
            if (mob.LeashHolder is null && mob.PanicTicks == 0)
                return SortChests(mob, speed);
            LeaveChest(mob); // else it would slide with its hands in the chest
        }
        return mob.Owner is not null && mob.LeashHolder is null && FollowOwner(mob, speed);
    }

    // --- Slimes and magma cubes ---

    private void Hop(Mob mob, BedrockConnection? target)
    {
        ShowTarget(mob, target);
        var size = mob.Variant ?? 4;
        var magma = mob.Kind == MobKind.MagmaCube;
        if (target is not null && mob.AttackCooldown == 0 && Math.Sqrt(Distance2(mob, target.Position.X, target.Position.Z)) < mob.Width / 2 + 0.4
            && target.Position.Y > mob.Y && target.Position.Y - BedrockConnection.EyeHeight < mob.Y + mob.Height)
        {
            var damage = magma ? size switch { 4 => 6, 2 => 4, _ => 3 } : size switch { 4 => 4, 2 => 2, _ => 0 };
            if (damage > 0)
            {
                mob.AttackCooldown = 10;
                Hit(mob, target, Scaled(damage));
            }
        }
        if (!mob.OnGround)
            return;
        mob.Vx = mob.Vz = 0;
        if (--mob.HopTicks > 0)
            return;
        // Ticks between two hops: longer for magma cubes, shorter when it hunts.
        var (min, max) = (magma, target is not null) switch
        {
            (false, false) => (10, 30), (false, true) => (3, 10), (true, false) => (40, 120), _ => (13, 40),
        };
        mob.HopTicks = _random.Next(min, max + 1);
        if (target is not null)
            Look(mob, target.Position.X, target.Position.Z);
        else if (_random.Next(3) == 0)
            mob.Yaw = _random.Next(360);
        var attribute = magma ? size switch { 4 => 0.75, 2 => 0.66, _ => 0.6 } : size switch { 4 => 0.6, 2 => 0.4, _ => 0.3 };
        var yaw = mob.Yaw * Math.PI / 180;
        double dx = -Math.Sin(yaw) * attribute * 0.45, dz = Math.Cos(yaw) * attribute * 0.45;
        if (target is null && DropAhead(mob, dx, dz) > 3)
        {
            mob.Yaw = (mob.Yaw + 180) % 360;
            return;
        }
        mob.OnGround = false;
        (mob.Vx, mob.Vy, mob.Vz) = (dx, magma ? 0.42 + size * 0.1 : 0.42, dz); // Java's jump strength
        server.PlaySound(mob.Kind == MobKind.SulfurCube ? mob.Baby ? "mob.sulfur_cube.small.jump" : "mob.sulfur_cube.jump" : (magma ? "mob.magmacube." : "mob.slime.") + (size > 1 ? "big" : "small"), mob.X, mob.Y, mob.Z, mob.World);
    }

    // A slime that dies leaves 2 to 4 of half its size.
    private void Split(Mob mob)
    {
        if (mob.Kind == MobKind.SulfurCube)
            SplitCube(mob);
        if (mob.Kind != MobKind.Slime && mob.Kind != MobKind.MagmaCube || mob.Variant is not > 1)
            return;
        var size = mob.Variant.Value / 2;
        for (int i = 0, count = _random.Next(2, 5); i < count; i++)
        {
            var side = mob.Width / 4;
            if (Spawn(mob.Kind, mob.X + (i % 2 == 0 ? side : -side), mob.Y + 0.5, mob.Z + (i < 2 ? side : -side), mob.World) is not { } child)
                continue;
            SetSize(child, size);
            (child.NameTag, child.Persistent, child.Cave) = (mob.NameTag, mob.Persistent, mob.Cave);
        }
    }

    // Only small slimes give slime balls, only the larger magma cubes give cream.
    private static bool DropsLoot(Mob mob) =>
        mob.Kind == MobKind.Slime ? mob.Variant == 1 : mob.Kind != MobKind.MagmaCube || mob.Variant > 1;

    // --- Endermen ---

    // Looked in the eyes (within 64 blocks, not through a carved pumpkin): it gets angry. Teleports now and then.
    private void WatchStares(Mob mob, BedrockConnection? player, double distance, bool day)
    {
        if (mob.AngerTicks == 0 && player is { Dead: false } && distance < 64 && player.GameMode is not (GameMode.Creative or GameMode.Spectator)
            && Stares(player, mob) && player.Inventory.Armour[0]?.Type.Name != "minecraft:carved_pumpkin" && LineOfSight(mob, player))
        {
            Anger(mob, player);
            server.PlaySound("mob.endermen.stare", mob.X, mob.Y, mob.Z, mob.World);
        }
        if (mob.AngerTicks > 0)
        {
            // Far from its target, it comes closer at once now and then.
            if (mob.AngryAt is { } target && target.World == mob.World && Distance2(mob, target) > 16 * 16 && _random.Next(20) == 0)
                Teleport(mob, target.Position.X, target.Position.Y - BedrockConnection.EyeHeight, target.Position.Z, 8);
        }
        // About every 15 seconds (30 at most in vanilla); sooner in the daylight.
        else if (_random.Next(300) == 0 || day && _random.Next(20) == 0 && SkyAbove(mob))
            Teleport(mob, mob.X, mob.Y, mob.Z, 32);
    }

    internal static bool Stares(BedrockConnection player, Mob mob)
    {
        double dx = mob.X - player.Position.X, dy = mob.Y + mob.Height * 0.9 - player.Position.Y, dz = mob.Z - player.Position.Z;
        var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (length < 0.01)
            return false;
        double yaw = player.Yaw * Math.PI / 180, pitch = player.Pitch * Math.PI / 180;
        var dot = (-Math.Sin(yaw) * Math.Cos(pitch) * dx - Math.Sin(pitch) * dy + Math.Cos(yaw) * Math.Cos(pitch) * dz) / length;
        return dot > 1 - 0.025 / length; // Java's EnderMan.isLookingAtMe
    }

    /// <summary>Moves a mob at once to a random floor within <paramref name="range"/> blocks of a point, in loaded chunks only.</summary>
    internal bool Teleport(Mob mob, double x, double y, double z, int range)
    {
        for (var i = 0; i < 64; i++)
        {
            int tx = (int)Math.Floor(x) + _random.Next(-range, range + 1), tz = (int)Math.Floor(z) + _random.Next(-range, range + 1);
            if (mob.World!.LoadedChunk(tx >> 4, tz >> 4) is null)
                continue;
            if (FindFloor(mob.World!, tx, (int)Math.Floor(y) + _random.Next(-range / 2, range / 2 + 1), tz, 16, (int)Math.Ceiling(mob.Height)) is not { } feet)
                continue;
            server.PlaySound("mob.endermen.portal", mob.X, mob.Y, mob.Z, mob.World);
            JumpTo(mob, tx + 0.5, feet, tz + 0.5);
            server.PlaySound("mob.endermen.portal", mob.X, mob.Y, mob.Z, mob.World);
            return true;
        }
        return false;
    }

    // At once, without the client sliding it there.
    private void JumpTo(Mob mob, double x, double y, double z)
    {
        (mob.X, mob.Y, mob.Z) = (x, y, z);
        (mob.Vx, mob.Vy, mob.Vz, mob.FallDistance, mob.Path, mob.WanderTarget) = (0, 0, 0, 0, null, null);
        mob.LastSent = (x, y, z, mob.Yaw);
        Broadcast(mob, EntityPackets.MoveAbsolute(mob.EntityId, x, y, z, 0, mob.Yaw, true, teleport: true));
    }

    // An enderman is never hit by a projectile: it teleports away.
    private bool Dodges(Mob mob, DamageSource? source)
    {
        if (mob.Kind != MobKind.Enderman || source?.Cause != DamageCause.Projectile && !server.Projectiles.Hitting)
            return false;
        Teleport(mob, mob.X, mob.Y, mob.Z, 32);
        return true;
    }

    // --- Physics extras: climbing, water ---

    // Spiders go up the walls they walk into.
    private void Climb(Mob mob)
    {
        if (mob.Kind != MobKind.Spider && mob.Kind != MobKind.CaveSpider)
            return;
        var climbing = (mob.Vx != 0 || mob.Vz != 0) && Collides(mob, mob.X + mob.Vx, mob.Y, mob.Z + mob.Vz);
        if (climbing)
        {
            mob.Vy = 0.2;
            mob.FallDistance = 0;
        }
        if (climbing == mob.Climbing)
            return;
        mob.Climbing = climbing;
        Broadcast(mob, mob.DataPacket());
    }

    // Endermen are hurt by water; zombies, husks and frostbites with their head in it turn into drowned and zombies. True: it is gone.
    private bool Soak(Mob mob, bool inWater, long tick)
    {
        if (mob.Kind == MobKind.Enderman)
        {
            if (!inWater || tick % 10 != 0)
                return false;
            Damage(mob, 1, null, source: DamageSource.Drowning());
            if (!mob.Dead)
                Teleport(mob, mob.X, mob.Y, mob.Z, 32);
            return mob.Dead;
        }
        if (mob.Kind != MobKind.Zombie && mob.Kind != MobKind.Husk && mob.Kind != MobKind.Frostbite)
            return false;
        if (mob.WetTicks < DrownTicks && !(inWater && WaterAt(mob.World!, mob.X, mob.Y + mob.Height * 0.85, mob.Z)))
        {
            mob.WetTicks = 0;
            return false;
        }
        mob.WetTicks++;
        if (mob.WetTicks == DrownTicks)
        {
            Broadcast(mob, mob.DataPacket()); // starts shaking; nothing stops it now
            Broadcast(mob, EntityPackets.Event(mob.EntityId, 16)); // zombie converting
        }
        if (mob.WetTicks < DrownTicks + ShakeTicks)
            return false;
        server.PlaySound(mob.Kind == MobKind.Husk ? "mob.husk.convert_to_zombie" : mob.Kind == MobKind.Frostbite ? "mob.frostbite.converted_to_zombie" : "mob.drowned.say",
            mob.X, mob.Y, mob.Z, mob.World);
        return Convert(mob, mob.Kind == MobKind.Zombie ? MobKind.Drowned : MobKind.Zombie) is not null;
    }

    /// <summary>Replaces a mob with another kind at the same place, keeping its age, name and share of health.</summary>
    internal Mob? Convert(Mob mob, MobKind kind)
    {
        if (Spawn(kind, mob.X, mob.Y, mob.Z, mob.World) is not { } other)
        {
            mob.WetTicks = mob.SnowTicks = 0; // refused by a plugin
            return null;
        }
        (other.Yaw, other.Baby, other.AgeTicks, other.NameTag, other.Persistent, other.Cave) =
            (mob.Yaw, mob.Baby, mob.AgeTicks, mob.NameTag, mob.Persistent, mob.Cave);
        other.Health = Math.Max(1, other.MaxHealth * mob.Health / mob.MaxHealth);
        other.Trident = false; // what drowned was not holding one
        Remove(mob, EntityDespawnReason.Removed);
        return other;
    }

    // --- Effects of the hits ---

    private void Afflict(Mob mob, BedrockConnection player)
    {
        var hard = server.Config.Difficulty == Difficulty.Hard;
        var easy = server.Config.Difficulty == Difficulty.Easy;
        var (effect, seconds) = mob.Kind == MobKind.CaveSpider ? (EffectType.Poison, easy ? 0 : hard ? 15 : 7)
            : mob.Kind == MobKind.Bee ? (EffectType.Poison, easy ? 0 : hard ? 18 : 10)
            : mob.Kind == MobKind.Husk ? (EffectType.Hunger, 30)
            : mob.Kind == MobKind.WitherSkeleton ? (EffectType.Wither, 10)
            : mob.Kind == MobKind.Frostbite ? (EffectType.Freezing, FrostbiteSeconds)
            : (default, 0);
        if (seconds > 0)
            player.AddEffect(new EffectInstance(effect, 0, seconds * 20), EffectChangeCause.Potion);
    }

    // --- Pets ---

    private static readonly FrozenDictionary<string, string[]> TameItems = new Dictionary<string, string[]>
    {
        ["minecraft:wolf"] = ["bone"], ["minecraft:cat"] = ["cod", "salmon"],
        ["minecraft:parrot"] = ["wheat_seeds", "pumpkin_seeds", "melon_seeds", "beetroot_seeds", "torchflower_seeds"],
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, int> WolfHealing = new Dictionary<string, int>
    {
        ["porkchop"] = 6, ["cooked_porkchop"] = 16, ["cod"] = 4, ["salmon"] = 4, ["tropical_fish"] = 2, ["pufferfish"] = 2, ["cooked_cod"] = 10,
        ["cooked_salmon"] = 12, ["beef"] = 6, ["cooked_beef"] = 16, ["chicken"] = 4, ["cooked_chicken"] = 12, ["mutton"] = 4,
        ["cooked_mutton"] = 12, ["rotten_flesh"] = 8, ["rabbit"] = 6, ["cooked_rabbit"] = 10, ["rabbit_stew"] = 20,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, int> HorseTemper = new Dictionary<string, int>
    {
        ["wheat"] = 3, ["sugar"] = 3, ["apple"] = 3, ["carrot"] = 3, ["golden_carrot"] = 5, ["golden_apple"] = 10,
    }.ToFrozenDictionary();

    // Tamed by being ridden until it stops bucking.
    private static bool TamedByRiding(MobKind kind) => kind == MobKind.Horse || kind == MobKind.Donkey || kind == MobKind.Mule;

    // Who owns it, kept in the save: the account when there is one, else the name.
    internal static string OwnerKey(BedrockConnection player) => player.Identity?.Xuid is { Length: > 0 } xuid ? xuid : player.Name;

    private BedrockConnection? OwnerOf(Mob mob)
    {
        foreach (var player in _playerScratch)
            if (OwnerKey(player) == mob.Owner)
                return player;
        return null;
    }

    // Taming, healing, sitting down and getting up. Null: not for us, the other interactions go on.
    private bool? InteractPet(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        var item = name?["minecraft:".Length..];
        if (TamedByRiding(mob.Kind) && !mob.Tamed && !mob.Saddled && !mob.Baby)
        {
            if (item is not null && mob.Temper < 100 && HorseTemper.TryGetValue(item, out var temper))
            {
                mob.Temper = Math.Min(100, mob.Temper + temper);
                mob.Persistent = true;
                Use();
                return true;
            }
            return item is "saddle" ? false : item is "name_tag" ? null : mob.Rider is null && server.Vehicles.Mount(player, mob);
        }
        if (!TameItems.TryGetValue(mob.Kind.Id, out var bait))
            return null;
        if (!mob.Tamed)
        {
            if (item is null || !bait.Contains(item) || mob.AngerTicks > 0)
                return null;
            Use();
            mob.Persistent = true;
            if (_random.Next(100) < 33)
                Tame(mob, player);
            else
                Broadcast(mob, EntityPackets.Event(mob.EntityId, 6)); // taming failed: smoke
            return true;
        }
        if (mob.Owner != OwnerKey(player) || item is "name_tag")
            return null;
        if (mob.Kind == MobKind.Wolf && item is not null && mob.Health < mob.MaxHealth && WolfHealing.TryGetValue(item, out var heal))
        {
            mob.Health = Math.Min(mob.MaxHealth, mob.Health + heal);
            Use();
            return true;
        }
        if (Eats(mob.Kind, player.HeldItem))
            return null; // breeding
        mob.Sitting = !mob.Sitting;
        Broadcast(mob, mob.DataPacket());
        return true;

        void Use()
        {
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
        }
    }

    internal void Tame(Mob mob, BedrockConnection player)
    {
        mob.Owner = OwnerKey(player);
        mob.Master = player;
        mob.Tamed = mob.Persistent = true;
        mob.AngryAt = null;
        mob.AngerTicks = 0;
        mob.Sitting = TameItems.ContainsKey(mob.Kind.Id);
        if (mob.Kind == MobKind.Wolf)
            mob.MaxHealth = mob.Health = 40;
        if (mob.Kind == MobKind.Wolf || mob.Kind == MobKind.Cat)
            mob.Colour = 14; // red collar
        Broadcast(mob, mob.DataPacket());
        Broadcast(mob, EntityPackets.Event(mob.EntityId, 7)); // taming succeeded: hearts
    }

    // An untamed horse under its rider: tamed or bucks, the calmer the likelier (Java's RunAroundLikeCrazyGoal odds).
    private void Buck(Mob mob, BedrockConnection rider)
    {
        Stop(mob, null, null);
        if (_random.Next(50) != 0)
            return;
        if (_random.Next(100) < mob.Temper)
        {
            Tame(mob, rider);
            return;
        }
        mob.Temper = Math.Min(100, mob.Temper + 5);
        server.Vehicles.Dismount(rider);
        Broadcast(mob, EntityPackets.Event(mob.EntityId, 6));
    }

    // Starts beyond 10 blocks and stops at 2 (parrots 5 and 1); beyond 12 it appears next to its owner.
    // ponytail: only within the 64 blocks where mobs think; a pet left farther waits there.
    private bool FollowOwner(Mob mob, double speed)
    {
        if (!TameItems.ContainsKey(mob.Kind.Id))
            return false; // horses stay where they are left
        if (mob.Master is not { Dead: false } owner || owner.World != mob.World)
            return false;
        var parrot = mob.Kind == MobKind.Parrot;
        var distance = Math.Sqrt(Distance2(mob, owner));
        if (distance < (parrot ? 1 : 2) || !mob.Following && distance < (parrot ? 5 : 10))
        {
            mob.Following = false;
            return false;
        }
        mob.Following = true;
        double x = owner.Position.X, y = owner.Position.Y - BedrockConnection.EyeHeight, z = owner.Position.Z;
        if (distance > 12)
            for (var i = 0; i < 10; i++)
            {
                int tx = (int)Math.Floor(x) + _random.Next(-3, 4), tz = (int)Math.Floor(z) + _random.Next(-3, 4);
                if (FindFloor(mob.World!, tx, (int)Math.Floor(y) + 1, tz, 3, 1) is not { } feet)
                    continue;
                JumpTo(mob, tx + 0.5, feet, tz + 0.5);
                return true;
            }
        if (mob.Kind.Movement == MobMovement.Fly)
            HeadTo(mob, x, y + 1, z, 0.2);
        else
            MoveTowards(mob, x, y, z, speed * 1.2, pathfind: true);
        return true;
    }
}
