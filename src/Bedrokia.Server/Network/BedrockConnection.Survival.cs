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
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

/// <summary>Special foods, and the enchantments of tridents, maces and boots (figures of minecraft.wiki, Bedrock Edition).</summary>
public sealed partial class BedrockConnection
{
    private bool _smashing; // the mace hit being dealt is a smash
    private float _launchedFrom = float.NaN; // height a wind burst threw the player from
    private (int X, int Y, int Z) _frostAt;

    // --- Food ---

    private static bool AlwaysEdible(string name) => name is "minecraft:chorus_fruit" or "minecraft:honey_bottle" or "minecraft:suspicious_stew" or "minecraft:ominous_bottle";

    // Effects of Mojang's vanilla_items data; the stew's by its meta (Dragonfly, MIT, suspicious_stew_type.go).
    private void FoodEffects(ItemStack eaten)
    {
        void Give(EffectType type, int amplifier, float seconds, double chance = 1)
        {
            if (chance >= 1 || Random.Shared.NextDouble() < chance)
                AddEffect(new EffectInstance(type, amplifier, (int)(seconds * 20)), EffectChangeCause.Potion);
        }

        switch (eaten.Type.Name)
        {
            case "minecraft:rotten_flesh": Give(EffectType.Hunger, 0, 30, 0.8); break;
            case "minecraft:chicken": Give(EffectType.Hunger, 0, 30, 0.3); break;
            case "minecraft:spider_eye": Give(EffectType.Poison, 0, 5); break;
            case "minecraft:poisonous_potato": Give(EffectType.Poison, 0, 5, 0.6); break;
            case "minecraft:pufferfish":
                Give(EffectType.Poison, 1, 60);
                Give(EffectType.Nausea, 0, 15);
                Give(EffectType.Hunger, 2, 15);
                break;
            case "minecraft:honey_bottle": RemoveEffect(EffectType.Poison, EffectChangeCause.Milk); break;
            case "minecraft:ominous_bottle": Give(EffectType.BadOmen, Math.Clamp((int)eaten.Meta, 0, 4), 6000); break;
            case "minecraft:chorus_fruit": ChorusTeleport(); break;
            case "minecraft:suspicious_stew":
                switch (eaten.Meta)
                {
                    case 0 or 10: Give(EffectType.NightVision, 0, 5); break;
                    case 1: Give(EffectType.JumpBoost, 0, 5); break;
                    case 2: Give(EffectType.Weakness, 0, 7); break;
                    case 3 or 11: Give(EffectType.Blindness, 0, 6); break;
                    case 4: Give(EffectType.Poison, 0, 11); break;
                    case 5 or 6: Give(EffectType.Saturation, 0, 0.3f); break;
                    case 7: Give(EffectType.FireResistance, 0, 3); break;
                    case 8: Give(EffectType.Regeneration, 0, 7); break;
                    case 9: Give(EffectType.Wither, 0, 7); break;
                    case 12: Give(EffectType.Nausea, 0, 7); break;
                }
                break;
        }
    }

    // Up to 16 tries within 8 blocks, on the first floor found with room for the player. A plugin that refuses the
    // move (PlayerMove) refuses the teleport.
    private void ChorusTeleport()
    {
        if (_server.World is null)
            return;
        for (var attempt = 0; attempt < 16; attempt++)
        {
            int x = (int)MathF.Floor(Position.X) + Random.Shared.Next(-8, 9), z = (int)MathF.Floor(Position.Z) + Random.Shared.Next(-8, 9);
            var y = Math.Clamp((int)MathF.Floor(Position.Y - EyeHeight) + Random.Shared.Next(-8, 9), Chunk.MinY + 1, Chunk.MaxY - 1);
            while (y > Chunk.MinY + 1 && World.GetBlock(x, y - 1, z) is { } below && !Entities.BlockPhysics.IsSolid(below))
                y--;
            if (!Entities.BlockPhysics.IsSolid(World.GetBlock(x, y - 1, z)) || !Free(x, y, z) || !Free(x, y + 1, z))
                continue;
            var to = new Vector3(x + 0.5f, y + EyeHeight, z + 0.5f);
            if (_server.Events.HasPlayerMove)
            {
                var ev = new PlayerMoveEvent(this, new Vector3(Position.X, Position.Y, Position.Z), to, Yaw, Pitch, true);
                if (!_server.Events.OnMove(ev))
                    return;
                to = ev.To;
            }
            if (Riding is not null)
                _server.Vehicles.Dismount(this, teleport: false);
            _server.PlaySound("mob.shulker.teleport", Position.X, Position.Y, Position.Z, World);
            _fallPeak = float.NaN;
            Teleport(to.X, to.Y - EyeHeight, to.Z);
            _server.PlaySound("mob.shulker.teleport", to.X, to.Y, to.Z, World);
            return;
        }

        bool Free(int x, int y, int z) => World.GetBlock(x, y, z) is { } block && !Entities.BlockPhysics.IsSolid(block) && !Fluids.IsLiquid(block);
    }

    // --- Weapons ---

    /// <summary>Feet in water: what Impaling needs, and Riptide.</summary>
    internal bool InWater => UnderWater(Position.Y - EyeHeight + 0.2f);

    // Smite, Bane of Arthropods and Impaling: 2.5 a level against what they are made for.
    private static float BonusAgainst(ItemStack? held, Mob mob) => 2.5f * (
        (MobManager.IsUndead(mob.Kind) ? Enchanting.Level(held, "smite") : 0)
        + (MobManager.IsArthropod(mob.Kind) ? Enchanting.Level(held, "bane_of_arthropods") : 0)
        + (MobManager.IsWet(mob) ? Enchanting.Level(held, "impaling") : 0));

    private static float ImpalingBonus(ItemStack? held, BedrockConnection victim) => victim.InWater ? 2.5f * Enchanting.Level(held, "impaling") : 0;

    // Breach: a mace ignores 15 % of the armour per level.
    private static float ArmourLeft(DamageSource? source) =>
        source is { Cause: DamageCause.PlayerAttack, Attacker: BedrockConnection { HeldItem: { Type.Name: "minecraft:mace" } mace } }
            ? 1 - 0.15f * Math.Min(4, Enchanting.Level(mace, "breach")) : 1;

    // Wind Burst: a smash that landed throws its player up; coming back down to that height does not hurt.
    private void WindBurstAfterSmash()
    {
        if (!_smashing)
            return;
        _smashing = false;
        if (Enchanting.Level(Inventory.Held, "wind_burst") is not (> 0 and var level))
            return;
        SetMotion(0, level switch { 1 => 1.2, 2 => 1.75, _ => 2.2 }, 0);
        _launchedFrom = Position.Y;
        _server.PlaySound("wind_charge.burst", Position.X, Position.Y, Position.Z, World);
    }

    // Riptide: in water the trident carries its player instead of leaving the hand; out of it nothing happens.
    // ponytail: no damage to what the player flies into.
    private bool Riptide(ItemStack trident)
    {
        var level = Enchanting.Level(trident, "riptide");
        if (level == 0)
            return false;
        if (!InWater)
            return true;
        var strength = 3 * (1 + level) / 4f;
        if (_server.Events.HasTridentRiptide)
        {
            var ev = new TridentRiptideEvent(this, strength);
            if (!_server.Events.OnTridentRiptide(ev))
                return true;
            strength = ev.Strength;
        }
        float yaw = Yaw * MathF.PI / 180, pitch = Pitch * MathF.PI / 180;
        SetMotion(-MathF.Sin(yaw) * MathF.Cos(pitch) * strength, -MathF.Sin(pitch) * strength, MathF.Cos(yaw) * MathF.Cos(pitch) * strength);
        _server.PlaySound($"item.trident.riptide_{Math.Clamp(level, 1, 3)}", Position.X, Position.Y, Position.Z, World);
        WearHeld(1);
        return true;
    }

    /// <summary>A geyser throws the player up: what it had fallen so far no longer counts.</summary>
    internal void Launch(double speed)
    {
        SetMotion(0, speed, 0);
        _fallPeak = float.NaN;
    }

    // --- Boots ---

    // Frost Walker: water sources around the feet freeze as the player walks to another block, then melt.
    // ponytail: the melting is not saved; ice formed just before a restart, or in a chunk unloaded meanwhile, stays.
    private void TickFrostWalker()
    {
        if (_server.World is null || Dead || !_onGround)
            return;
        (int X, int Y, int Z) at = ((int)MathF.Floor(Position.X), (int)MathF.Floor(Position.Y - EyeHeight - 0.05f), (int)MathF.Floor(Position.Z));
        if (at == _frostAt)
            return;
        _frostAt = at;
        if (Enchanting.Level(Inventory.Armour[3], "frost_walker") is not (> 0 and var level))
            return;
        var (world, ice, radius) = (World, Blocks.Get("frosted_ice", ("age", 0)), 2 + Math.Min(level, 2));
        for (var x = at.X - radius; x <= at.X + radius; x++)
        for (var z = at.Z - radius; z <= at.Z + radius; z++)
        {
            if ((x - at.X) * (x - at.X) + (z - at.Z) * (z - at.Z) > radius * radius || SpawnProtected(x, z)
                || world.GetBlock(x, at.Y, z) is not { } water || !IsWater(water) || !Fluids.IsSource(water)
                || world.GetBlock(x, at.Y + 1, z) is not { IsAir: true }
                || _server.Events.HasBlockForm && !_server.Events.OnBlockForm(new BlockFormEvent(new BlockPos(x, at.Y, z), water.NetworkId, ice.NetworkId)))
                continue;
            _server.SetBlockAndUpdate(x, at.Y, z, ice, world);
            var (ix, iz) = (x, z);
            _server.Schedule(60 + Random.Shared.Next(60), () =>
            {
                if (world.GetBlock(ix, at.Y, iz)?.Name == "minecraft:frosted_ice")
                    _server.SetBlockAndUpdate(ix, at.Y, iz, Fluids.Source("water"), world);
            });
        }
    }
}
