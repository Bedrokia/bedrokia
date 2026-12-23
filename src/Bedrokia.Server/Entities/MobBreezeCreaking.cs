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
using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    internal bool ShootsNext; // breeze: a leap, then a wind charge
    internal bool HeartSearched;
    internal (int X, int Y, int Z)? Heart; // creaking: the creaking_heart it is tied to
}

public sealed partial class MobManager
{
    // --- Breeze ---

    // Leaps around its target and shoots a wind charge between two leaps.
    private void ThinkBreeze(Mob mob, BedrockConnection target)
    {
        if (!mob.OnGround)
            return; // in the air: keeps its momentum
        Stop(mob, target.Position.X, target.Position.Z);
        if (mob.AttackCooldown > 0)
            return;
        var shoot = mob.ShootsNext && LineOfSight(mob, target);
        mob.ShootsNext = !shoot;
        mob.AttackCooldown = 20;
        if (shoot)
        {
            var from = new Vector3((float)mob.X, (float)(mob.Y + mob.Height / 2), (float)mob.Z);
            var direction = Vector3.Normalize(new Vector3(target.Position.X, target.Position.Y - 0.7f, target.Position.Z) - from);
            Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventAttack));
            server.Projectiles.Shoot(mob, ProjectileManager.BreezeWindCharge, from + direction * 0.6f, direction * 0.7f, mob.Kind.Damage);
            server.PlaySound("mob.breeze.shoot", mob.X, mob.Y, mob.Z, mob.World);
            return;
        }
        // Lands 4 to 8 blocks from the target, on safe ground, at most 10 blocks away from here.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var angle = _random.NextDouble() * 2 * Math.PI;
            var away = 4 + _random.NextDouble() * 4;
            var x = target.Position.X + Math.Cos(angle) * away;
            var z = target.Position.Z + Math.Sin(angle) * away;
            var (dx, dz) = (x - mob.X, z - mob.Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            int bx = (int)Math.Floor(x), bz = (int)Math.Floor(z);
            if (length is < 2 or > 10 || FindFloor(mob.World!, bx, (int)Math.Floor(mob.Y) + 2, bz, 5, 2) is not { } y
                || mob.World!.GetBlock(bx, y - 1, bz) is { } ground && Dangerous(ground))
                continue;
            // 0.8 up is about 20 ticks in the air; with the 0.91 air friction that covers 9.4 times the first step.
            (mob.Vx, mob.Vy, mob.Vz) = (dx / 9.4, 0.8, dz / 9.4);
            mob.OnGround = false;
            server.PlaySound("mob.breeze.jump", mob.X, mob.Y, mob.Z, mob.World);
            return;
        }
    }

    // --- Creaking ---

    // True when the creaking does nothing this tick: gone with its heart or the night, or a player looks at it.
    private bool HoldCreaking(Mob mob, bool day)
    {
        if (HeartOf(mob) is { } heart && (day || mob.World!.GetBlock(heart.X, heart.Y, heart.Z) is { } block && block.Name != "minecraft:creaking_heart"))
        {
            Remove(mob, EntityDespawnReason.Removed);
            return true;
        }
        foreach (var player in _playerScratch)
        {
            if (player.World != mob.World || player.Dead || player.GameMode is GameMode.Creative or GameMode.Spectator || !LooksAt(player, mob))
                continue;
            mob.Vx = mob.Vz = 0;
            mob.Path = null;
            return true;
        }
        return false;
    }

    // The heart it is tied to: searched once, where vanilla spawns a creaking around it (16 blocks aside, 8 up or down).
    // ponytail: found again after a restart instead of saved; one summoned without a heart is an ordinary mob, as vanilla.
    private static (int X, int Y, int Z)? HeartOf(Mob mob)
    {
        if (mob.HeartSearched || mob.World is not { } world)
            return mob.Heart;
        mob.HeartSearched = true;
        int cx = (int)Math.Floor(mob.X), cy = (int)Math.Floor(mob.Y), cz = (int)Math.Floor(mob.Z);
        var nearest = int.MaxValue;
        for (var x = -16; x <= 16; x++)
        for (var z = -16; z <= 16; z++)
        for (var y = -8; y <= 8; y++)
        {
            var d = x * x + y * y + z * z;
            if (d < nearest && world.GetBlock(cx + x, cy + y, cz + z)?.Name == "minecraft:creaking_heart")
                (nearest, mob.Heart) = (d, (cx + x, cy + y, cz + z));
        }
        return mob.Heart;
    }

    // Vanilla's test for the enderman's stare: the nearer, the wider the angle (0.5 / distance).
    private static bool LooksAt(BedrockConnection player, Mob mob)
    {
        var to = new Vector3((float)mob.X, (float)(mob.Y + mob.Height * 0.85), (float)mob.Z) - new Vector3(player.Position.X, player.Position.Y, player.Position.Z);
        var distance = to.Length();
        if (distance is > 32 or < 0.01f)
            return false;
        float yaw = player.Yaw * MathF.PI / 180, pitch = player.Pitch * MathF.PI / 180;
        var look = new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        return Vector3.Dot(look, to / distance) > 1 - 0.5f / distance && LineOfSight(mob, player);
    }
}
