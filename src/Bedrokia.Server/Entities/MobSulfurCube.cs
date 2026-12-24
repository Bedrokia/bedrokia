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

using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    /// <summary>What the block inside a sulfur cube makes of it (index in <see cref="ActorProperties"/>); 0 for a free cube and any other mob.</summary>
    internal int Archetype => Kind == MobKind.SulfurCube ? ActorProperties.ArchetypeOf(Carried?.Type.Name) : 0;

    internal long PickupAt, PushSoundAt; // ticks from which it may take a block again, and play its push sound again
    internal (int X, int Y, int Z) TrailAt = (0, int.MinValue, 0);
}

// Sulfur cubes: with a block inside they are a ball that is hit, pushed, bounces, slides or floats.
// Values of each block family from Mojang's sulfur_cube.json (1.26.70), launch speeds from minecraft.wiki.
// ponytail: a lit fuse is not saved (unloaded meanwhile, the cube comes back unlit), and cubes do not follow a player holding what they eat.
public sealed partial class MobManager
{
    private const double BallGravity = 0.08, BounceFrom = 0.2; // slower than this on the floor it stops instead of bouncing
    private const int CubeFuse = 120, PickupPause = 100;

    /// <summary>One family of blocks. Resistance under 0 makes hits stronger; Up and Away: speed given by a hit.</summary>
    private sealed record Ball(double Resistance, double Bounce, double Friction, double AirDrag, double Push, bool Floats,
        double SoundFrom, double SoundEvery, double Away = 0.4125, double Up = 0.09);

    private static readonly Dictionary<string, Ball> Balls = new()
    {
        ["bouncy"] = new(-2, 0.9, 0.3, 0.01, 3, true, 0.2, 0.7, Up: 0.105),
        ["regular"] = new(-1, 0.5, 0.3, 0.1, 2, true, 0.1, 0.7),
        ["slow_bouncy"] = new(0.4, 0.6, 0.3, 0.05, 0.3, false, 0, 0.7),
        ["slow_flat"] = new(0.5, 0.4, 0.4, 0.1, 0.3, false, 0, 0.7),
        ["fast_flat"] = new(-1, 0.5, 0.2, 0.01, 3, false, 0.2, 0.7, Away: 0.9125),
        ["light"] = new(-1, 1, 0.3, 1.8, 2, true, 0.1, 0.7, Up: 0.18),
        ["fast_sliding"] = new(0.5, 0.1, 0.05, 0.01, 0.5, false, 0, 0.4, Away: 0.6625),
        ["slow_sliding"] = new(0.8, 0.1, 0.05, 0.01, 0.2, false, 0, 1),
        ["sticky"] = new(-2, 0, 2, 0.01, 3, false, 0.1, 1),
        ["high_resistance"] = new(0.7, 0.2, 1, 0.01, 0.3, false, 0, 2),
        ["explosive"] = new(-1, 0.5, 0.3, 0.3, 2, true, 0, 0.7),
        ["hot"] = new(-1, 0.5, 0.3, 0.1, 2, true, 0.1, 0.7),
        ["cold"] = new(0.5, 0.1, 0.05, 0.01, 0.5, false, 0, 0.4, Away: 0.6625),
    };

    // By archetype index: asked every tick.
    private static readonly Ball?[] BallByIndex = [.. ActorProperties.Archetypes.Select(a => Balls.GetValueOrDefault(a))];

    private static Ball? BallOf(Mob mob) => mob.Kind == MobKind.SulfurCube ? BallByIndex[mob.Archetype] : null;

    private static bool Is(Mob mob, string archetype) => mob.Kind == MobKind.SulfurCube && ActorProperties.Archetypes[mob.Archetype] == archetype;

    // Blue ice has no sounds of its own.
    private void BallSound(Mob mob, string sound) =>
        server.PlaySound($"mob.sulfur_cube.{(Is(mob, "cold") ? "fast_sliding" : ActorProperties.Archetypes[mob.Archetype])}.{sound}", mob.X, mob.Y, mob.Z, mob.World);

    // --- Size ---

    /// <summary>Small (young) or medium sulfur cube: 4 or 8 health, half or whole box.</summary>
    private static void SetCubeSize(Mob mob, bool small)
    {
        mob.Variant = small ? 1 : 2;
        mob.MaxHealth = small ? 4 : 8;
        mob.Health = Math.Min(small ? mob.Health : mob.Health + 4, mob.MaxHealth);
    }

    // A medium cube that dies leaves two small ones.
    private void SplitCube(Mob mob)
    {
        if (mob.Baby)
            return;
        foreach (var side in (double[])[-0.25, 0.25])
            if (Spawn(mob.Kind, mob.X + side, mob.Y, mob.Z, mob.World) is { } child)
            {
                MakeBaby(child);
                (child.NameTag, child.Persistent, child.Cave) = (mob.NameTag, mob.Persistent, mob.Cave);
            }
    }

    // --- Its block ---

    // A player gives it a block, exchanges it or takes it back with shears, lights a TNT one, feeds a small one.
    private bool InteractSulfurCube(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        if (mob.Kind != MobKind.SulfurCube || name is null)
            return false;
        if (mob.Baby)
        {
            if (name != "minecraft:slime_ball" || mob.State.GrowthPaused)
                return false;
            mob.Persistent = true;
            mob.AgeTicks = Math.Min(0, mob.AgeTicks + AdultAgeTicks / 10);
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        if (mob.FuseTicks > 0)
            return false; // lit: too late
        if (name is "minecraft:flint_and_steel" or "minecraft:fire_charge" && Is(mob, "explosive"))
        {
            if (!LightCube(mob, CubeFuse))
                return true;
            if (name == "minecraft:flint_and_steel")
                player.WearHeld(1);
            else if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        if (DropRules.IsTool(name, "shears") && mob.Carried is { } inside && !player.Sneaking)
        {
            Swallow(mob, null);
            DropAt(inside);
            player.WearHeld(1);
            return true;
        }
        if (ActorProperties.ArchetypeOf(name) == 0 || mob.Carried?.Type.Name == name)
            return false;
        var old = mob.Carried;
        Swallow(mob, player.HeldItem!.Split(1));
        mob.Persistent = true;
        if (!creative)
            player.Send(player.Inventory.ConsumeHeld());
        if (old is not null)
            DropAt(old);
        return true;

        void DropAt(ItemStack stack) => server.DropItem(stack, (float)mob.X, (float)mob.Y + 0.5f, (float)mob.Z, world: mob.World);
    }

    private void Swallow(Mob mob, ItemStack? block)
    {
        mob.Carried = block;
        mob.PanicTicks = 0;
        mob.Path = null;
        if (block is null)
            mob.PickupAt = server.CurrentTick + PickupPause;
        else
        {
            mob.Yaw = MathF.Round(mob.Yaw / 90) * 90; // a block stays straight
            mob.Effects?.Remove(EffectType.Poison);
        }
        server.PlaySound(block is null ? "mob.sulfur_cube.eject" : "mob.sulfur_cube.absorb", mob.X, mob.Y, mob.Z, mob.World);
        Broadcast(mob, mob.DataPacket());
        Broadcast(mob, InventoryPackets.MobEquipment(mob.EntityId, block, 0, 0));
    }

    // --- Every tick ---

    private void TickCube(Mob mob, long tick)
    {
        if (BallOf(mob) is not { } ball)
        {
            // ponytail: takes only what lies at its feet (vanilla walks up to 8 blocks to it); the server has no mob griefing setting to ask.
            if (!mob.Baby && tick >= mob.PickupAt && (tick + mob.EntityId) % 10 == 0 && PickUpOne(mob, tick, n => ActorProperties.ArchetypeOf(n) > 0) is { } found)
            {
                Swallow(mob, found);
                mob.Persistent = true;
            }
            return;
        }
        foreach (var player in _playerScratch)
            if (player.World == mob.World && !player.Dead && player.GameMode != Core.GameMode.Spectator)
                PushBall(mob, ball, player, tick);
        if (HolderPosition(mob) is var (hx, _, hz) && Math.Sqrt(Distance2(mob, hx, hz)) is > 3 and var away)
        {
            var pull = Math.Min(0.1, (away - 3) * 0.05) / away;
            mob.Vx += (hx - mob.X) * pull;
            mob.Vz += (hz - mob.Z) * pull;
        }

        if (Is(mob, "hot") && tick % 10 == 0)
            BurnAround(mob);
        else if (Is(mob, "cold"))
            FreezeUnder(mob);
        else if (Is(mob, "explosive"))
        {
            if (mob.FuseTicks > 0)
            {
                if (--mob.FuseTicks > 0)
                    return;
                Explode(mob); // removed at once: it does not split
                mob.Health = 0;
            }
            else if (tick % 10 == 0 && (mob.FireTicks > 0
                     || Redstone.PowerAt(mob.World!, (int)Math.Floor(mob.X), (int)Math.Floor(mob.Y + 0.01), (int)Math.Floor(mob.Z)) > 0))
                LightCube(mob, CubeFuse);
        }
    }

    private bool LightCube(Mob mob, int fuse)
    {
        if (mob.FuseTicks > 0 || !Is(mob, "explosive"))
            return false;
        if (server.Events.HasTntPrime)
        {
            var ev = new TntPrimeEvent(mob.EntityId, new BlockPos((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y), (int)Math.Floor(mob.Z)), fuse, "sulfur_cube");
            if (!server.Events.OnTntPrime(ev))
                return false;
            fuse = ev.FuseTicks;
        }
        mob.FuseTicks = Math.Max(1, fuse);
        Broadcast(mob, mob.DataPacket());
        server.PlaySound("random.fuse", mob.X, mob.Y, mob.Z, mob.World);
        return true;
    }

    // Hot: hurts who touches it, but not other balls (a TNT one is lit), nor who wears Frost Walker.
    private void BurnAround(Mob mob)
    {
        const double range = 0.4;
        foreach (var player in _playerScratch)
            if (player.World == mob.World && !player.Dead && Touches(mob, player, range) && Enchanting.Level(player.Inventory.Armour[3], "frost_walker") == 0)
                player.Damage(1, mob.X, mob.Z, source: DamageSource.Magma(), knockback: 0);
        foreach (var other in _mobs.ToList())
            if (other != mob && other.World == mob.World && !other.Dead && (BallOf(other) is null || Is(other, "explosive"))
                && Math.Max(Math.Abs(other.X - mob.X), Math.Abs(other.Z - mob.Z)) < (other.Width + mob.Width) / 2 + range
                && other.Y < mob.Y + mob.Height + range && other.Y + other.Height > mob.Y - range)
                Damage(other, 1, null, source: DamageSource.Magma());
    }

    // Cold: the water around the block it rolls on freezes.
    private void FreezeUnder(Mob mob)
    {
        (int X, int Y, int Z) at = ((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y - 0.05), (int)Math.Floor(mob.Z));
        if (!mob.OnGround || at == mob.TrailAt)
            return;
        mob.TrailAt = at;
        server.FreezeWater(mob.World!, at.X, at.Y, at.Z, 3);
    }

    // --- Hits and pushes ---

    /// <summary>A hit on a cube with a block: true when it only launches it (or does nothing), false for what still hurts (fire, lava, the void...).</summary>
    private bool HitBall(Mob mob, DamageSource source, (double X, double Z)? from, int knockback)
    {
        var magma = source == DamageSource.Magma();
        if (BallOf(mob) is not { } ball || !magma && source.Cause is not (DamageCause.EntityAttack or DamageCause.PlayerAttack or DamageCause.Projectile
                or DamageCause.Explosion or DamageCause.Fall or DamageCause.Contact or DamageCause.Freezing or DamageCause.Suffocation)
            && !(source.Cause == DamageCause.Custom && from is not null && source.Description != "lightning")) // dispensed projectiles, falling blocks
            return false;
        mob.HurtTicks = 10;
        mob.CalmTicks = 0;
        if (magma)
            LightCube(mob, CubeFuse);
        else if (source.Cause == DamageCause.Explosion)
            LightCube(mob, _random.Next(15, 61));
        if (from is not var (x, z))
            return true;
        double dx = mob.X - x, dz = mob.Z - z, length = Math.Max(0.01, Math.Sqrt(dx * dx + dz * dz));
        var strength = (1 - ball.Resistance) * (1 + knockback);
        (mob.Vx, mob.Vy, mob.Vz) = (dx / length * ball.Away * strength, ball.Up * (1 - ball.Resistance), dz / length * ball.Away * strength);
        BallSound(mob, "hit");
        return true;
    }

    private static bool Touches(Mob mob, BedrockConnection player, double range)
    {
        var feet = player.Position.Y - BedrockConnection.EyeHeight;
        return Math.Max(Math.Abs(player.Position.X - mob.X), Math.Abs(player.Position.Z - mob.Z)) < mob.Width / 2 + 0.3 + range
            && feet < mob.Y + mob.Height + range && feet + 1.8 > mob.Y - range;
    }

    // The "ball" push of the file: away from the player, harder the faster they walk into it.
    private void PushBall(Mob mob, Ball ball, BedrockConnection player, long tick)
    {
        if (!Touches(mob, player, 0.05) || player.Position.Y - BedrockConnection.EyeHeight > mob.Y + mob.Height - 0.1) // standing on it
            return;
        double dx = mob.X - player.Position.X, dz = mob.Z - player.Position.Z, length = Math.Sqrt(dx * dx + dz * dz);
        if (length < 0.01)
            return;
        double px = player.Position.X - player.BallStep.X, pz = player.Position.Z - player.BallStep.Z;
        var kick = Math.Clamp((px * dx + pz * dz) / length * 0.3, 0, 0.5);
        var push = 0.05 * ball.Push + kick;
        mob.Vx += dx / length * push;
        mob.Vz += dz / length * push;
        if (mob.OnGround)
            mob.Vy += kick * 0.3;
        if (push > ball.SoundFrom && tick >= mob.PushSoundAt)
        {
            mob.PushSoundAt = tick + (int)(ball.SoundEvery * 20);
            BallSound(mob, "push");
        }
    }

    // --- Movement ---

    // ponytail: ice under it does not make it faster and currents do not carry it, as for the other mobs.
    private void Roll(Mob mob, Ball ball)
    {
        var world = mob.World!;
        double half = mob.Width / 2 - 0.01, height = mob.Height - 0.01;
        var still = mob.Vx == 0 && mob.Vy == 0 && mob.Vz == 0;
        double air = 1 - 0.09 * ball.AirDrag, gravity = 0;
        if (LiquidTop(mob) is { } top)
        {
            mob.FallDistance = 0;
            var rise = top - mob.Height * 0.6 - mob.Y;
            if (ball.Floats)
            {
                if (still && Math.Abs(rise) < 0.02)
                {
                    mob.OnGround = true; // at rest on the water: a far one costs nothing
                    return;
                }
                mob.Vy = (mob.Vy + Math.Clamp(rise * 0.1, -0.08, 0.06)) * 0.8;
                if (Math.Abs(rise) < 0.02 && Math.Abs(mob.Vy) < 0.005)
                    mob.Vy = 0;
                air = 0.9;
            }
            else
            {
                if (still && mob.OnGround && Collides(mob, mob.X, mob.Y - 0.02, mob.Z))
                    return;
                mob.Vy = (mob.Vy - 0.02) * 0.8;
                air = 0.8;
            }
        }
        else
        {
            if (still && mob.OnGround && Collides(mob, mob.X, mob.Y - 0.02, mob.Z))
                return;
            gravity = BallGravity;
            mob.Vy = (mob.Vy - gravity) * air;
        }
        mob.Vx = Math.Clamp(mob.Vx, -4, 4);
        mob.Vy = Math.Clamp(mob.Vy, -4, 4);
        mob.Vz = Math.Clamp(mob.Vz, -4, 4);

        // Short steps: a fast one must not pass through a thin wall.
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(mob.Vy), Math.Max(Math.Abs(mob.Vx), Math.Abs(mob.Vz))) / 0.25));
        bool bounced = false, landed = false;
        for (var i = 0; i < steps; i++)
        {
            var dy = mob.Vy / steps;
            if (dy != 0 && !bounced)
            {
                if (!Collides(mob, mob.X, mob.Y + dy, mob.Z))
                {
                    mob.Y += dy;
                    landed = false;
                }
                else if (dy > 0)
                {
                    mob.Vy *= -ball.Bounce;
                    bounced = true;
                }
                else
                {
                    var floor = BlockPhysics.Land(world, mob.X, mob.Y + dy, mob.Z, mob.Y, half, height);
                    // Its speed when it touched the floor, not at the end of the tick: else each bounce would gain some.
                    var impact = -mob.Vy - gravity * (1 - (i + Math.Clamp((mob.Y - floor) / -dy, 0, 1)) / steps);
                    mob.Y = floor;
                    bounced = impact > BounceFrom && ball.Bounce > 0;
                    landed = !bounced;
                    mob.Vy = bounced ? impact * ball.Bounce : 0;
                    if (bounced)
                        server.PlaySound("mob.sulfur_cube.bounce", mob.X, mob.Y, mob.Z, world);
                }
            }
            mob.Vx = Slide(mob.Vx, mob.Vx / steps, 0);
            mob.Vz = Slide(mob.Vz, 0, mob.Vz / steps);
        }
        mob.OnGround = landed;
        var friction = landed ? air * Math.Max(0, 1 - 0.4 * ball.Friction) : air;
        mob.Vx *= friction;
        mob.Vz *= friction;
        if (Math.Abs(mob.Vx) < 0.005 && Math.Abs(mob.Vz) < 0.005)
            mob.Vx = mob.Vz = 0;
        if (mob.Y < Chunk.MinY - 32)
            Damage(mob, 1000, null, source: DamageSource.Void());

        // One step sideways; a wall sends it back.
        double Slide(double speed, double dx, double dz)
        {
            if (speed == 0)
                return 0;
            if (!Collides(mob, mob.X + dx, mob.Y, mob.Z + dz))
            {
                mob.X += dx;
                mob.Z += dz;
                return speed;
            }
            if (Math.Abs(speed) > BounceFrom && ball.Bounce > 0)
                server.PlaySound("mob.sulfur_cube.bounce", mob.X, mob.Y, mob.Z, world);
            return -speed * ball.Bounce;
        }
    }

    // The surface of the water or lava its feet are in, looked for up to 3 blocks up; null when dry.
    private static double? LiquidTop(Mob mob)
    {
        int x = (int)Math.Floor(mob.X), y = (int)Math.Floor(mob.Y), z = (int)Math.Floor(mob.Z);
        double? top = null;
        for (var up = 0; up < 3 && Fluids.IsLiquid(mob.World!.GetBlock(x, y + up, z)); up++)
            top = y + up + 8 / 9.0;
        return top;
    }

    // --- Golden dandelion ---

    /// <summary>A golden dandelion stops a young mob from growing, a second one lets it grow again. True when the item was meant for that.</summary>
    private bool PauseGrowth(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        if (name != "minecraft:golden_dandelion" || !mob.Baby || mob.Kind.Hostile || IsUndead(mob.Kind) || mob.Kind == MobKind.Villager)
            return false;
        if (server.CurrentTick < mob.DandelionAt)
            return true;
        mob.DandelionAt = server.CurrentTick + 40;
        mob.State.GrowthPaused = !mob.State.GrowthPaused;
        mob.Persistent = true;
        server.PlaySound(mob.State.GrowthPaused ? "mob.pause_growth" : "mob.reset_growth", mob.X, mob.Y, mob.Z, mob.World);
        for (var i = 0; i < 7; i++)
            server.SpawnParticle("minecraft:villager_happy", (float)(mob.X + (_random.NextDouble() - 0.5) * 2 * mob.Width),
                (float)(mob.Y + _random.NextDouble() * mob.Height + 0.3), (float)(mob.Z + (_random.NextDouble() - 0.5) * 2 * mob.Width), mob.World);
        if (!creative)
            player.Send(player.Inventory.ConsumeHeld());
        return true;
    }
}
