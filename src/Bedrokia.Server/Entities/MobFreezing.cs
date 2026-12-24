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

namespace Bedrokia.Server.Entities;

public sealed partial class Mob
{
    /// <summary>Cold built up by powder snow or the Freezing effect (0 to 140), and ticks spent in the snow before turning into a frostbite.</summary>
    internal int ColdTicks, SnowTicks;
}

// Mobs in the cold: powder snow, the Freezing effect, and zombies turning into frostbites. Values from bedrock-samples and minecraft.wiki.
// ponytail: slimes hop and a ridden horse runs as fast as ever, their moves do not go through EffectSpeed.
public sealed partial class MobManager
{
    internal const int FreezeTicks = 140;
    private const int FreezeInterval = 10, FrostbiteSeconds = 3;

    private static int MeleeCooldown(Mob mob) => mob.Kind == MobKind.Frostbite ? 30 : 20;

    private static bool FreezeImmune(MobKind kind) => IsUndead(kind) || kind == MobKind.PolarBear || kind == MobKind.SnowGolem || kind == MobKind.Creaking
        || kind == MobKind.EnderDragon || kind == MobKind.EnderCrystal;

    private static bool InPowderSnow(Mob mob) =>
        mob.World!.GetBlock((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y), (int)Math.Floor(mob.Z))?.Name == "minecraft:powder_snow";

    // Leather horse armour is the only leather a mob can wear here.
    private static bool WearsLeather(Mob mob) => mob.Body?.Type.Name.StartsWith("minecraft:leather_") == true;

    private static byte[] ColdPacket(Mob mob) => EntityPackets.SetFloat(mob.EntityId, EntityPackets.KeyFreezing, mob.ColdTicks / (float)FreezeTicks);

    // As for players: cold builds up for 7 s, then hurts every 2 s; it goes away twice as fast.
    private void Freeze(Mob mob, long tick)
    {
        if (tick % FreezeInterval != 0 || mob.Dead || FreezeImmune(mob.Kind))
            return;
        var cold = !mob.Burning && !WearsLeather(mob) && (mob.EffectLevel(EffectType.Freezing) > 0 || InPowderSnow(mob));
        var ticks = cold ? Math.Min(FreezeTicks, mob.ColdTicks + FreezeInterval) : Math.Max(0, mob.ColdTicks - 2 * FreezeInterval);
        if (ticks != mob.ColdTicks)
        {
            mob.ColdTicks = ticks;
            Broadcast(mob, ColdPacket(mob));
        }
        if (cold && ticks == FreezeTicks && tick % 40 == 0)
            Damage(mob, mob.Kind == MobKind.Blaze || mob.Kind == MobKind.MagmaCube || mob.Kind == MobKind.Strider ? 5 : 1, null, source: DamageSource.Freezing());
    }

    // Zombies and husks turn into frostbites after 7 s in powder snow and 15 s of shaking; leaving it stops that. True: it is gone.
    private bool Frost(Mob mob)
    {
        if (mob.Kind != MobKind.Zombie && mob.Kind != MobKind.Husk)
            return false;
        var shaking = mob.SnowTicks >= FreezeTicks;
        if (mob.WetTicks >= DrownTicks || WearsLeather(mob) || !InPowderSnow(mob))
        {
            mob.SnowTicks = 0;
            if (shaking)
                Broadcast(mob, mob.DataPacket());
            return false;
        }
        mob.SnowTicks++;
        if (mob.SnowTicks == FreezeTicks)
            Broadcast(mob, mob.DataPacket()); // starts shaking
        if (mob.SnowTicks < FreezeTicks + ShakeTicks)
            return false;
        server.PlaySound("mob.zombie.converted_to_frostbite", mob.X, mob.Y, mob.Z, mob.World);
        return Convert(mob, MobKind.Frostbite) is not null;
    }
}
