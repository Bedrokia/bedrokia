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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

/// <summary>What the mobs with special attacks remember (<see cref="MobManager"/>, MobBosses.cs).</summary>
internal sealed class BossState
{
    public long Flags;
    public int Phase;        // dragon: 0 circling, 1 strafing, 2 charging, 3 perched
    public int Timer;        // ticks spent in the phase, casting or charging
    public int Charge;       // wither: invulnerable ticks left when it appears
    public int Special;      // ticks before the next sonic boom or vexes; block break of the wither
    public int Shots;        // wither skulls fired, dragon breaths
    public int Life;         // summoned vex: ticks before it withers
    public int Peek;         // shulker: 0 closed to 100 open
    public float PerchDamage;
    public (double X, double Y, double Z) Home;
    public (double X, double Y, double Z)? Aim;
    public Mob? Crystal;
    public Dictionary<BedrockConnection, int>? Anger;             // warden
    public Dictionary<BedrockConnection, Vector3>? LastPositions; // warden
}

/// <summary>Special attacks: warden, evoker, wither, ender dragon and shulker. Figures are Java's unless said otherwise.</summary>
public sealed partial class MobManager
{
    internal const int WitherChargeTicks = 220, WardenAngry = 80;
    private const int Circling = 0, Strafing = 1, Charging = 2, Perched = 3;
    private const uint KeyInvulnerableTicks = 48, KeyPeek = 64; // gophertunnel entity_metadata.go (MIT)

    private sealed record Hazard(Mob Owner, World World, Vector3 At, float Radius, float Growth, float Damage)
    {
        public int Delay;    // fangs: ticks before they bite
        public int Duration; // clouds: ticks left; 0 for fangs
        public int Age;
        public long EntityId;
    }

    private readonly List<Hazard> _hazards = [];

    // --- Points called by Mobs.cs and Projectiles.cs ---

    private static bool HasBossBar(Mob mob) => mob.Kind == MobKind.Wither || mob.Kind == MobKind.EnderDragon;

    // A new mob: false when a plugin refuses the dragon.
    private bool StartBoss(Mob mob)
    {
        if (mob.Kind == MobKind.EnderDragon
            && !server.Events.OnDragonSpawn(new DragonSpawnEvent((ulong)mob.EntityId, new((float)mob.X, (float)mob.Y, (float)mob.Z))))
            return false;
        if (HasBossBar(mob) || mob.Kind == MobKind.EnderCrystal)
            mob.Persistent = true;
        if (mob.Kind == MobKind.Wither)
        {
            mob.Boss = new BossState { Charge = WitherChargeTicks };
            mob.Health = mob.Kind.MaxHealth / 3;
            server.PlaySound("mob.wither.spawn", mob.X, mob.Y, mob.Z, mob.World);
        }
        return true;
    }

    private static void ShowBoss(Mob mob, BedrockConnection player)
    {
        if (HasBossBar(mob))
            player.Send(Packets.BossEventShow(mob.EntityId, mob.NameTag ?? (mob.Kind == MobKind.Wither ? "Wither" : "Ender Dragon"), mob.Health / mob.Kind.MaxHealth));
        if (mob.Boss is { Peek: > 0 } open)
            player.Send(EntityPackets.SetInt(mob.EntityId, KeyPeek, open.Peek));
    }

    private static bool BossImmune(Mob mob, DamageSource? source) => mob.Boss is { Charge: > 0 } && source?.Cause != DamageCause.Void;

    /// <summary>Arrows and tridents bounce off a wither below half its health, a perched dragon and a closed shulker.</summary>
    internal static bool DeflectsArrows(Mob mob) =>
        mob.Kind == MobKind.Wither && mob.Health <= mob.Kind.MaxHealth / 2
        || mob.Kind == MobKind.EnderDragon && mob.Boss?.Phase == Perched
        || mob.Kind == MobKind.Shulker && (mob.Boss?.Peek ?? 0) == 0;

    private void BossHurt(Mob mob, float amount, BedrockConnection? killer, DamageSource source)
    {
        if (HasBossBar(mob))
            Broadcast(mob, Packets.BossEventHealth(mob.EntityId, Math.Clamp(mob.Health / mob.Kind.MaxHealth, 0, 1)));
        if (mob.Kind == MobKind.EnderDragon || mob.Kind == MobKind.EnderCrystal || mob.Kind == MobKind.Shulker)
            mob.Vx = mob.Vy = mob.Vz = 0; // nothing pushes them
        if (mob.Kind == MobKind.EnderCrystal && mob.Dead)
        {
            foreach (var dragon in _mobs.Where(m => m.Boss?.Crystal == mob).ToList())
            {
                dragon.Boss!.Crystal = null;
                Damage(dragon, 10, null, killer, source: DamageSource.Explosion());
            }
            if (source.Cause != DamageCause.Explosion)
                server.Explode(mob.X, mob.Y, mob.Z, 6, mob.World);
            mob.DeathTicks = 20; // gone at once
        }
        else if (mob.Dead)
            return;
        else if (mob.Kind == MobKind.Warden && killer is { GameMode: not (GameMode.Creative or GameMode.Spectator) })
            AngerWarden(mob, killer, 100);
        else if (mob.Kind == MobKind.Wither)
            (mob.Boss ??= new BossState()).Special = 20; // breaks what is around it
        else if (mob.Kind == MobKind.EnderDragon && mob.Boss is { Phase: Perched } perched
                 && (perched.PerchDamage += amount) > mob.Kind.MaxHealth / 4)
            SetPhase(mob, perched, Circling);
        else if (mob.Kind == MobKind.Shulker && mob.Health < mob.Kind.MaxHealth / 2 && _random.Next(4) == 0)
            TeleportShulker(mob);
    }

    // True when the mob was handled here; false: Think goes on with the common behaviour.
    private bool ThinkBoss(Mob mob, BedrockConnection? player, double distance, long tick)
    {
        if (mob.Kind == MobKind.EnderCrystal)
            return true;
        if (mob.Kind == MobKind.Vex)
        {
            // A summoned vex does not last.
            if (mob.Boss is { } vex && --vex.Life <= 0)
            {
                vex.Life = 20;
                Damage(mob, 1, null, source: DamageSource.Starvation());
            }
            return mob.Dead;
        }
        if (mob.Kind == MobKind.Warden)
            ThinkWarden(mob, mob.Boss ??= new BossState());
        else if (mob.Kind == MobKind.Evoker)
            return ThinkEvoker(mob, mob.Boss ??= new BossState(), player, distance);
        else if (mob.Kind == MobKind.Wither)
            ThinkWither(mob, mob.Boss ??= new BossState(), player, distance);
        else if (mob.Kind == MobKind.EnderDragon)
            ThinkDragon(mob, mob.Boss ??= new BossState(), player, distance, tick);
        else if (mob.Kind == MobKind.Shulker)
            ThinkShulker(mob, mob.Boss ??= new BossState(), player, distance);
        else
            return false;
        return true;
    }

    private BedrockConnection? Prey(Mob mob, BedrockConnection? player, double distance, double range) =>
        player is { Dead: false, GameMode: not (GameMode.Creative or GameMode.Spectator) } && distance < range ? Allowed(mob, player) : null;

    private void SetCasting(Mob mob, BossState state, bool casting)
    {
        state.Flags = casting ? EntityPackets.FlagCasting : 0;
        Broadcast(mob, mob.DataPacket());
    }

    private static Vector3 Feet(BedrockConnection p) => new(p.Position.X, p.Position.Y - BedrockConnection.EyeHeight, p.Position.Z);

    // --- Warden ---

    private static void AngerWarden(Mob mob, BedrockConnection player, int amount)
    {
        var anger = (mob.Boss ??= new BossState()).Anger ??= [];
        anger[player] = Math.Min(150, anger.GetValueOrDefault(player) + amount);
    }

    private void ThinkWarden(Mob mob, BossState state)
    {
        var anger = state.Anger ??= [];
        state.Timer++;
        if (state.Timer % 20 == 0)
            foreach (var (who, level) in anger.ToList())
                if (level <= 1 || !who.IsInGame || who.Dead || who.World != mob.World || who.GameMode is GameMode.Creative or GameMode.Spectator)
                    anger.Remove(who);
                else
                    anger[who] = level - 1;
        if (state.Timer % 40 == 0)
            Listen(mob, state);

        BedrockConnection? prey = null;
        foreach (var (who, level) in anger)
            if (level >= WardenAngry && who is { IsInGame: true, Dead: false } && who.World == mob.World && (prey is null || level > anger[prey]))
                prey = who;
        prey = prey is null ? null : Allowed(mob, prey);
        ShowTarget(mob, prey);
        if (prey is null)
        {
            // Blind: walks to the last vibration it felt.
            state.Special = 200;
            state.Charge = 0;
            state.Shots = 0;
            if (state.Aim is { } heard && Distance2(mob, heard.X, heard.Z) > 4)
                MoveTowards(mob, heard.X, heard.Y, heard.Z, mob.Kind.Speed * 0.45, pathfind: true);
            else
                Stop(mob, null, null);
            return;
        }

        var feet = Feet(prey);
        var dist = Math.Sqrt(Distance2(mob, prey));
        var dy = Math.Abs(feet.Y - mob.Y);
        if (state.Shots > 0)
        {
            // Charging the sonic boom: it goes through walls, armour and shields.
            Stop(mob, feet.X, feet.Z);
            if (--state.Shots > 0)
                return;
            state.Special = 40;
            if (dist > 15 || dy > 20)
                return;
            var from = new Vector3((float)mob.X, (float)mob.Y + 1.6f, (float)mob.Z);
            var path = new Vector3(prey.Position.X, prey.Position.Y, prey.Position.Z) - from;
            for (var i = 1; i < path.Length() + 7; i++)
            {
                var at = from + Vector3.Normalize(path) * i;
                Broadcast(mob, EntityPackets.Particle("minecraft:sonic_explosion", mob.World!.Dimension, at.X, at.Y, at.Z));
            }
            server.PlaySound("mob.warden.sonic_boom", mob.X, mob.Y, mob.Z, mob.World, volume: 3);
            Hit(mob, prey, Scaled(10), armour: false);
            return;
        }
        if (dist < 1.2 + mob.Width && dy < 2)
        {
            if (mob.AttackCooldown == 0)
            {
                mob.AttackCooldown = 18;
                state.Special = Math.Max(state.Special, 40);
                Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventAttack));
                Hit(mob, prey, Scaled(mob.Kind.Damage));
            }
        }
        else if (--state.Special <= 0 && dist <= 15 && dy <= 20)
        {
            state.Shots = 34;
            server.PlaySound("mob.warden.sonic_charge", mob.X, mob.Y, mob.Z, mob.World, volume: 3);
            return;
        }
        MoveTowards(mob, feet.X, feet.Y, feet.Z, mob.Kind.Speed * 0.45, pathfind: true);
    }

    // ponytail: only players moving without sneaking are felt; blocks, projectiles and mobs would need a vibration source in the server.
    private void Listen(Mob mob, BossState state)
    {
        var before = state.LastPositions ?? [];
        var now = state.LastPositions = [];
        foreach (var p in _playerScratch)
        {
            if (p.World != mob.World || p.Dead || p.GameMode is GameMode.Creative or GameMode.Spectator)
                continue;
            var feet = Feet(p);
            var distance = Vector3.Distance(feet, new((float)mob.X, (float)mob.Y, (float)mob.Z));
            if (distance > 16)
                continue;
            now[p] = feet;
            if (p.Sneaking || !before.TryGetValue(p, out var old) || Vector3.Distance(old, feet) < 0.1f)
                continue;
            if (server.Events.HasSculkVibration
                && !server.Events.OnSculkVibration(new SculkVibrationEvent(new BlockPos((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y), (int)Math.Floor(mob.Z)),
                    (ulong)p.EntityId, "step", distance)))
                continue;
            state.Aim = (feet.X, feet.Y, feet.Z);
            AngerWarden(mob, p, 35);
        }
    }

    // --- Evoker ---

    private bool ThinkEvoker(Mob mob, BossState state, BedrockConnection? player, double distance)
    {
        if (state.Special > 0)
            state.Special--;
        var target = Target(mob, player, distance, day: false);
        if (target is null)
        {
            if (state.Timer > 0)
            {
                state.Timer = 0;
                SetCasting(mob, state, false);
            }
            return false; // wanders like the others
        }
        ShowTarget(mob, target);
        if (state.Timer > 0)
        {
            Stop(mob, target.Position.X, target.Position.Z);
            if (--state.Timer > 0)
                return true;
            if (state.Phase == 1)
                SummonVexes(mob);
            else
                CastFangs(mob, target);
            SetCasting(mob, state, false);
            return true;
        }
        if (mob.AttackCooldown == 0)
        {
            // Vexes first when few are left around (three more every 17 s), else the fangs (every 5 s).
            var vexes = state.Special == 0 && _mobs.Count(m => m.Kind == MobKind.Vex && m.World == mob.World && !m.Dead && Distance2(m, mob.X, mob.Z) < 16 * 16) < 8;
            state.Phase = vexes ? 1 : 0;
            if (vexes)
                state.Special = 340;
            mob.AttackCooldown = 100;
            state.Timer = 20;
            SetCasting(mob, state, true);
            server.PlaySound(vexes ? "mob.evocation_illager.prepare_summon" : "mob.evocation_illager.prepare_attack", mob.X, mob.Y, mob.Z, mob.World);
            return true;
        }
        // Keeps away from the player.
        if (Distance2(mob, target) < 8 * 8)
            MoveTowards(mob, 2 * mob.X - target.Position.X, mob.Y, 2 * mob.Z - target.Position.Z, mob.Kind.Speed * 0.45, pathfind: false);
        else
            Stop(mob, target.Position.X, target.Position.Z);
        return true;
    }

    private void SummonVexes(Mob mob)
    {
        for (var i = 0; i < 3; i++)
            if (Spawn(MobKind.Vex, mob.X + _random.Next(-2, 3), mob.Y + 1, mob.Z + _random.Next(-2, 3), mob.World) is { } vex)
                vex.Boss = new BossState { Life = 20 * (30 + _random.Next(90)) };
    }

    // Two rings around the evoker when the target is close, else a line of 16 towards it.
    private void CastFangs(Mob mob, BedrockConnection target)
    {
        double minY = Math.Min(mob.Y, Feet(target).Y), maxY = Math.Max(mob.Y, Feet(target).Y) + 1;
        var angle = Math.Atan2(target.Position.Z - mob.Z, target.Position.X - mob.X);
        if (Distance2(mob, target) < 9)
        {
            for (var i = 0; i < 5; i++)
                AddFang(mob, 1.5, angle + i * Math.PI * 0.4, minY, maxY, 0);
            for (var i = 0; i < 8; i++)
                AddFang(mob, 2.5, angle + i * Math.PI / 4 + Math.PI * 0.4, minY, maxY, 3);
        }
        else
            for (var i = 0; i < 16; i++)
                AddFang(mob, 1.25 * (i + 1), angle, minY, maxY, i);
    }

    private void AddFang(Mob mob, double away, double angle, double minY, double maxY, int warmup)
    {
        double x = mob.X + Math.Cos(angle) * away, z = mob.Z + Math.Sin(angle) * away;
        if (FindFloor(mob.World!, (int)Math.Floor(x), (int)Math.Floor(maxY), (int)Math.Floor(z), (int)(maxY - minY) + 2, 1) is not { } y)
            return;
        var fang = new Hazard(mob, mob.World!, new((float)x, y, (float)z), 0.75f, 0, 6) { Delay = warmup + 8, EntityId = server.NextEntityId() };
        _hazards.Add(fang);
        server.BroadcastIn(fang.World, EntityPackets.AddActor(fang.EntityId, "minecraft:evocation_fang", x, y, z, (float)(angle * 180 / Math.PI), 1, 1, 0, 0.5f, 0.8f, 0));
    }

    // Fangs biting and clouds of dragon's breath.
    private void TickBossHazards()
    {
        for (var i = _hazards.Count - 1; i >= 0; i--)
        {
            var h = _hazards[i];
            h.Age++;
            if (h.EntityId != 0)
            {
                if (h.Age == h.Delay)
                {
                    server.PlaySound("mob.evocation_fangs.attack", h.At.X, h.At.Y, h.At.Z, h.World);
                    HurtIn(h, h.Radius, 0.8f);
                }
                if (h.Age < h.Delay + 14)
                    continue;
                server.BroadcastIn(h.World, Packets.RemoveActor(h.EntityId));
                _hazards.RemoveAt(i);
                continue;
            }
            var radius = h.Radius + h.Growth * h.Age;
            if (h.Age % 10 == 0)
                for (var n = 0; n < 8; n++)
                {
                    var (a, r) = (_random.NextDouble() * Math.Tau, Math.Sqrt(_random.NextDouble()) * radius);
                    server.BroadcastIn(h.World, EntityPackets.Particle("minecraft:dragon_breath_lingering", h.World.Dimension, h.At.X + Math.Cos(a) * r, h.At.Y + 0.2, h.At.Z + Math.Sin(a) * r));
                }
            if (h.Age % 20 == 0)
                HurtIn(h, radius, 0.5f);
            if (h.Age >= h.Duration)
                _hazards.RemoveAt(i);
        }
    }

    // Magic: armour does not stop it.
    private void HurtIn(Hazard h, float radius, float height)
    {
        foreach (var p in _playerScratch)
        {
            if (p.World != h.World || p.Dead || !p.IsInGame)
                continue;
            var d = Feet(p) - h.At;
            if (d.X * d.X + d.Z * d.Z < radius * radius && d.Y < height && d.Y > -1.8f)
                Hit(h.Owner, p, h.Damage, armour: false);
        }
    }

    // --- Wither ---

    private void ThinkWither(Mob mob, BossState state, BedrockConnection? player, double distance)
    {
        var max = mob.Kind.MaxHealth;
        if (state.Charge > 0)
        {
            mob.Vx = mob.Vy = mob.Vz = 0;
            mob.Health = Math.Min(max, mob.Health + max * 2 / 3 / WitherChargeTicks);
            state.Charge--;
            if (state.Charge % 10 == 0)
            {
                Broadcast(mob, EntityPackets.SetInt(mob.EntityId, KeyInvulnerableTicks, state.Charge));
                Broadcast(mob, Packets.BossEventHealth(mob.EntityId, mob.Health / max));
            }
            if (state.Charge > 0)
                return;
            // The blast must not hurt the wither itself.
            state.Charge = 1;
            server.Explode(mob.X, mob.Y + mob.Height * 0.85, mob.Z, 7, mob.World);
            state.Charge = 0;
            return;
        }
        if (++state.Timer % 20 == 0 && mob.Health < max)
        {
            mob.Health = Math.Min(max, mob.Health + 1);
            Broadcast(mob, Packets.BossEventHealth(mob.EntityId, mob.Health / max));
        }
        if (state.Special > 0 && --state.Special == 0)
            BreakAround(mob);

        var target = Prey(mob, player, distance, 40);
        ShowTarget(mob, target);
        if (target is null)
        {
            HeadTo(mob, mob.X, mob.Y, mob.Z, 0, look: false);
            return;
        }
        // Hovers 5 blocks above its target, at its height once armoured.
        var armoured = mob.Health <= max / 2;
        var feet = Feet(target);
        var y = feet.Y + (armoured ? 0 : 5);
        if (Distance2(mob, target) > 9)
            HeadTo(mob, target.Position.X, y, target.Position.Z, mob.Kind.Speed);
        else
        {
            HeadTo(mob, mob.X, y, mob.Z, mob.Kind.Speed, look: false);
            Look(mob, target.Position.X, target.Position.Z);
        }
        if (mob.AttackCooldown == 0 && distance < 20 && LineOfSight(mob, target))
        {
            // Bedrock: three black skulls, then a slower blue one.
            mob.AttackCooldown = 40;
            var blue = ++state.Shots % 4 == 0;
            ShootFireball(mob, target, blue ? ProjectileManager.BlueWitherSkull : ProjectileManager.WitherSkull, blue ? 0.6f : 1.2f, Scaled(8), 0);
        }
    }

    // Everything breakable in the 3x4x3 blocks around it, as an explosion for the plugins (they can protect the blocks).
    private void BreakAround(Mob mob)
    {
        var world = mob.World!;
        int cx = (int)Math.Floor(mob.X), cy = (int)Math.Floor(mob.Y), cz = (int)Math.Floor(mob.Z);
        var blocks = new List<BlockPos>();
        for (var x = cx - 1; x <= cx + 1; x++)
        for (var y = cy; y <= cy + 3; y++)
        for (var z = cz - 1; z <= cz + 1; z++)
            if (world.GetBlock(x, y, z) is { IsAir: false, Unbreakable: false } b && !Fluids.IsLiquid(b) && b.Name != "minecraft:reinforced_deepslate")
                blocks.Add(new BlockPos(x, y, z));
        if (blocks.Count == 0)
            return;
        var ev = new ExplosionBlocksEvent(new((float)mob.X, (float)mob.Y, (float)mob.Z), blocks);
        if (server.Events.HasExplosionBlocks && !server.Events.OnExplosionBlocks(ev))
            return;
        foreach (var (x, y, z) in blocks)
        {
            if (world.GetBlock(x, y, z) is not { IsAir: false } block)
                continue;
            if (ev.DropItems)
            {
                if (world.GetBlockEntity(x, y, z)?.Items is { } contents)
                    for (var slot = 0; slot < contents.Size; slot++)
                        if (contents[slot] is { } stack)
                            server.DropItem(stack, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
                foreach (var drop in DropRules.Drops(block, null, _random))
                    server.DropItem(drop, x + 0.5f, y + 0.5f, z + 0.5f, world: world);
            }
            server.SetBlockAndUpdate(x, y, z, Blocks.Air, world);
        }
        server.PlaySound("mob.wither.break_block", mob.X, mob.Y, mob.Z, world);
    }

    // --- Ender dragon ---

    private void SetPhase(Mob mob, BossState state, int phase)
    {
        var ev = new DragonPhaseEvent((ulong)mob.EntityId, state.Phase, phase);
        if (!server.Events.OnDragonPhase(ev))
            return;
        state.Phase = ev.NewPhase;
        state.Timer = state.Shots = 0;
        state.PerchDamage = 0;
        state.Aim = null;
    }

    private void ThinkDragon(Mob mob, BossState state, BedrockConnection? player, double distance, long tick)
    {
        // ponytail: no exit portal in the server: the dragon circles and perches where it first appeared.
        if (state.Home == default)
            state.Home = (mob.X, mob.Y, mob.Z);
        var home = state.Home;
        var world = mob.World!;

        if (tick % 10 == 0)
        {
            state.Crystal = _mobs.Where(m => m.Kind == MobKind.EnderCrystal && m.World == world && !m.Dead
                    && Distance2(m, mob.X, mob.Z) + (m.Y - mob.Y) * (m.Y - mob.Y) < 32 * 32)
                .MinBy(m => Distance2(m, mob.X, mob.Z));
            if (state.Crystal is not null && mob.Health < mob.Kind.MaxHealth)
            {
                mob.Health = Math.Min(mob.Kind.MaxHealth, mob.Health + 1);
                Broadcast(mob, Packets.BossEventHealth(mob.EntityId, mob.Health / mob.Kind.MaxHealth));
            }
        }

        var target = Prey(mob, player, distance, ActiveRange);
        state.Timer++;
        // Its body hurts whoever it flies into.
        if (state.Phase != Perched && mob.AttackCooldown == 0 && target is not null && distance < 4 && Math.Abs(Feet(target).Y - mob.Y) < 4)
        {
            mob.AttackCooldown = 20;
            Hit(mob, target, Scaled(mob.Kind.Damage));
        }

        switch (state.Phase)
        {
            case Strafing when target is not null:
                HeadTo(mob, target.Position.X, target.Position.Y + 10, target.Position.Z, 0.6);
                if (state.Timer >= 5 && LineOfSight(mob, target))
                {
                    ShootFireball(mob, target, ProjectileManager.DragonFireball, 1.3f, 6, 0);
                    SetPhase(mob, state, Circling);
                }
                break;
            case Charging when state.Aim is { } aim || target is not null:
                var goal = state.Aim ??= (target!.Position.X, target.Position.Y, target.Position.Z);
                HeadTo(mob, goal.X, goal.Y, goal.Z, 0.9);
                if (Distance2(mob, goal.X, goal.Z) < 9 && Math.Abs(goal.Y - mob.Y) < 3)
                    SetPhase(mob, state, Circling);
                break;
            case Perched:
                Perch(mob, state, target, distance);
                break;
            case Circling:
                Circle(mob, state, target, distance);
                break;
            default: // strafing or charging without anyone left
                SetPhase(mob, state, Circling);
                break;
        }

        void Circle(Mob dragon, BossState s, BedrockConnection? prey, double away)
        {
            // Eight points on a ring of 40 blocks, one after the other; at each one it may land or attack.
            var node = (int)dragon.CircleAngle;
            double x = home.X + Math.Cos(node * Math.PI / 4) * 40, z = home.Z + Math.Sin(node * Math.PI / 4) * 40;
            HeadTo(dragon, x, home.Y + 10, z, 0.6);
            if (Distance2(dragon, x, z) > 25)
                return;
            dragon.CircleAngle = (node + 1) % 8;
            var crystals = _mobs.Count(m => m.Kind == MobKind.EnderCrystal && m.World == world && !m.Dead);
            if (_random.Next(crystals + 3) == 0)
                SetPhase(dragon, s, Perched);
            else if (prey is not null && (_random.Next((int)(away * away / 512) + 2) == 0 || _random.Next(crystals + 2) == 0))
                SetPhase(dragon, s, Strafing);
        }
    }

    private void Perch(Mob mob, BossState state, BedrockConnection? target, double distance)
    {
        var home = state.Home;
        if (state.Aim is null)
            state.Aim = (home.X, FindFloor(mob.World!, (int)Math.Floor(home.X), (int)home.Y + 40, (int)Math.Floor(home.Z), 80, 2) ?? home.Y, home.Z);
        var perch = state.Aim.Value;
        if (Distance2(mob, perch.X, perch.Z) + (perch.Y - mob.Y) * (perch.Y - mob.Y) > 4)
        {
            HeadTo(mob, perch.X, perch.Y, perch.Z, 0.6);
            state.Timer = 0; // counts from the landing
            return;
        }
        mob.Vx = mob.Vy = mob.Vz = 0;
        if (target is not null && distance < 20)
        {
            Look(mob, target.Position.X, target.Position.Z);
            if (state.Timer < 25)
                return;
            // Breathes on the ground between it and the player; takes off after four breaths.
            state.Timer = -60;
            var direction = Vector3.Normalize(Feet(target) - new Vector3((float)mob.X, (float)mob.Y, (float)mob.Z) + new Vector3(0.001f, 0, 0));
            var at = new Vector3((float)mob.X, 0, (float)mob.Z) + direction with { Y = 0 } * Math.Min(8, (float)distance);
            var y = FindFloor(mob.World!, (int)Math.Floor(at.X), (int)Math.Floor(mob.Y) + 2, (int)Math.Floor(at.Z), 8, 1) ?? (int)Math.Floor(mob.Y);
            server.PlaySound("mob.enderdragon.growl", mob.X, mob.Y, mob.Z, mob.World, volume: 3);
            _hazards.Add(new Hazard(mob, mob.World!, at with { Y = y }, 5, 0, 3) { Duration = 200 });
            if (++state.Shots >= 4)
                SetPhase(mob, state, Circling);
        }
        else if (state.Timer >= 100)
            SetPhase(mob, state, target is not null ? Charging : Circling);
    }

    // --- Shulker ---

    private void SetPeek(Mob mob, BossState state, int peek)
    {
        if (state.Peek == peek)
            return;
        server.PlaySound(peek > state.Peek ? "mob.shulker.open" : "mob.shulker.close", mob.X, mob.Y, mob.Z, mob.World);
        state.Peek = peek;
        Broadcast(mob, EntityPackets.SetInt(mob.EntityId, KeyPeek, peek));
    }

    private void ThinkShulker(Mob mob, BossState state, BedrockConnection? player, double distance)
    {
        mob.Vx = mob.Vz = 0;
        var target = Target(mob, player, distance, day: false);
        ShowTarget(mob, target);
        if (target is null)
        {
            // Peeks out now and then.
            if (state.Timer > 0)
            {
                if (--state.Timer == 0)
                    SetPeek(mob, state, 0);
            }
            else if (state.Peek == 100)
                SetPeek(mob, state, 0);
            else if (_random.Next(40) == 0)
            {
                state.Timer = 20 * (1 + _random.Next(3));
                SetPeek(mob, state, 30);
            }
            return;
        }
        state.Timer = 0;
        if (state.Peek != 100)
        {
            SetPeek(mob, state, 100);
            mob.AttackCooldown = 20; // opens before it shoots
            return;
        }
        if (mob.AttackCooldown > 0)
            return;
        mob.AttackCooldown = 20 + _random.Next(10) * 10;
        var from = new Vector3((float)mob.X, (float)mob.Y + mob.Height / 2, (float)mob.Z);
        var direction = Vector3.Normalize(Chest(target) - from);
        server.Projectiles.Shoot(mob, ProjectileManager.ShulkerBullet, from + direction * 0.9f, direction * 0.15f, Scaled(mob.Kind.Damage)).Target = target;
        server.PlaySound("mob.shulker.shoot", mob.X, mob.Y, mob.Z, mob.World);
    }

    private static Vector3 Chest(BedrockConnection p) => Feet(p) + new Vector3(0, 0.9f, 0);

    /// <summary>A shulker bullet turns towards its target (ponytail: straight at it, vanilla goes axis by axis around blocks).</summary>
    internal static Vector3 Steer(Vector3 at, Vector3 velocity, BedrockConnection target)
    {
        var to = Chest(target) - at;
        return to.LengthSquared() < 0.01f ? velocity : velocity + (Vector3.Normalize(to) * 0.15f - velocity) * 0.2f;
    }

    private void TeleportShulker(Mob mob)
    {
        // ponytail: only onto floors; walls and ceilings need the attach face shown to the clients.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            int x = (int)Math.Floor(mob.X) + _random.Next(-8, 9), y = (int)Math.Floor(mob.Y) + _random.Next(-8, 9), z = (int)Math.Floor(mob.Z) + _random.Next(-8, 9);
            if (!Standable(mob.World!, x, y, z, 1) || _mobs.Any(m => m != mob && m.World == mob.World && Math.Abs(m.X - x - 0.5) < 1 && Math.Abs(m.Y - y) < 1 && Math.Abs(m.Z - z - 0.5) < 1))
                continue;
            server.PlaySound("mob.shulker.teleport", mob.X, mob.Y, mob.Z, mob.World);
            (mob.X, mob.Y, mob.Z) = (x + 0.5, y, z + 0.5);
            mob.LastSent = (mob.X, mob.Y, mob.Z, mob.Yaw);
            Broadcast(mob, EntityPackets.MoveAbsolute(mob.EntityId, mob.X, mob.Y, mob.Z, 0, mob.Yaw, true, teleport: true));
            SetPeek(mob, mob.Boss ??= new BossState(), 0);
            return;
        }
    }

    // --- Their projectiles ---

    internal void BossProjectileHit(Projectile p, Vector3 at, BedrockConnection? player, Mob? mob)
    {
        if (p.Shooter is not { } shooter)
            return;
        var source = DamageSource.EntityAttack(shooter);
        if (p.Identifier == ProjectileManager.DragonFireball)
        {
            // Spreads a cloud of breath from 3 to 7 blocks in 30 seconds.
            _hazards.Add(new Hazard(shooter, p.World, at, 3, 4 / 600f, p.Damage) { Duration = 600 });
            return;
        }
        var health = player?.Health;
        if (player is not null)
            Hit(shooter, player, p.Damage);
        else if (mob is not null)
            Damage(mob, p.Damage, (p.Position.X, p.Position.Z), source: source);
        var hurt = player is not null && player.Health < health; // not in creative, behind a shield or cancelled by a plugin
        if (p.Identifier == ProjectileManager.ShulkerBullet)
        {
            server.PlaySound("mob.shulker.bullet.hit", at.X, at.Y, at.Z, p.World);
            if (hurt)
                player!.AddEffect(new EffectInstance(EffectType.Levitation, 0, 200));
            return;
        }
        var seconds = server.Config.Difficulty switch { Difficulty.Normal => 10, Difficulty.Hard => 40, _ => 0 };
        if (hurt && seconds > 0)
            player!.AddEffect(new EffectInstance(EffectType.Wither, 1, seconds * 20));
        // ponytail: the blue skull explodes like the black one; vanilla also lets it break hard blocks.
        server.Explode(at.X, at.Y, at.Z, 1, p.World);
    }
}
