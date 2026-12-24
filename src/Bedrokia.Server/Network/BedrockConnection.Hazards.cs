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

using Bedrokia.Protocol;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Custom.Blocks;

namespace Bedrokia.Server.Network;

/// <summary>
/// What the surroundings do to a player: lava, fire, drowning (air supply from Dragonfly, MIT, player.go tickAirSupply),
/// suffocation, cactus, magma, campfires, sweet berry bushes, wither roses and powder snow.
/// </summary>
public sealed partial class BedrockConnection
{
    private const int HazardInterval = 10; // half a second, vanilla's delay between two hits of the same hazard
    private const int MaxAir = 300, FreezeTicks = 140;
    private const float LowEyes = 0.4f; // eyes above the feet when swimming, gliding or crawling

    private int _hazardTicks, _air = MaxAir, _shownAir = MaxAir, _freezing, _buried;
    private bool _breathing = true, _shownBreathing = true, _inFire;
    private (float X, float Z) _bushAt;

    /// <summary>Ticks of air left under water (300 is full).</summary>
    public int AirSupply => _air;

    // Called every tick; blocks are looked at every half second only.
    private void TickHazards()
    {
        if (_server.World is null)
        {
            Burn();
            return; // no world loaded (tests)
        }
        if (Dead || _god || GameMode is GameMode.Creative or GameMode.Spectator)
        {
            ResetHazards();
            return;
        }
        // Nothing hurts before the client has the chunk it stands in: it cannot see it, nor move out of it.
        if (_portalCooldown > 0 || _viewRadius > 0 && !_sentChunks.Contains(World.ChunkKey(ChunkPosition.X, ChunkPosition.Z)))
            return;
        TickAir();
        if (++_hazardTicks % HazardInterval == 0)
            TouchBlocks();
        Burn();
    }

    private void ResetHazards()
    {
        FireTicks = _buried = 0;
        _inFire = false;
        (_air, _breathing) = (MaxAir, true);
        ShowAir();
        ShowFreezing(0);
    }

    // Burning: 1 a second, not on top of what the fire or lava itself does.
    private void Burn()
    {
        if (FireTicks <= 0)
            return;
        FireTicks--;
        if (FireTicks % 20 == 0 && !_inFire)
            HazardDamage(1, DamageSource.Fire(), armour: false);
    }

    /// <summary>
    /// Damage of the surroundings. Armour and Fire Protection are taken off before the event, as for a fall, so plugins
    /// see what the player really loses. It leaves no moment of invulnerability: standing on a campfire would
    /// otherwise protect from swords.
    /// </summary>
    private void HazardDamage(float amount, DamageSource source, bool armour)
    {
        if (armour)
            amount *= 1 - ArmourReduction(ArmourPoints());
        amount *= 1 - Math.Min(ProtectionPoints(source), 20) * 0.04f;
        var hurtTicks = _hurtTicks;
        _hurtTicks = 0;
        Damage(amount, Position.X, Position.Z, armour: false, source: source);
        _hurtTicks = hurtTicks;
    }

    private void Ignite(int ticks, string cause)
    {
        if (FireTicks <= 0 && _server.Events.HasPlayerCombust)
        {
            var ev = new PlayerCombustEvent(this, cause, ticks);
            if (!_server.Events.OnPlayerCombust(ev))
                return;
            ticks = ev.DurationTicks;
        }
        FireTicks = Math.Max(FireTicks, ticks);
    }

    // --- Air ---

    private float EyeY => _swimming || _gliding || _crawling ? Position.Y - EyeHeight + LowEyes : Sneaking ? Position.Y - 0.35f : Position.Y;

    /// <summary>True when the water at that height covers it (the surface of a source is a little under the block's top).</summary>
    private bool UnderWater(float y)
    {
        int bx = (int)MathF.Floor(Position.X), by = (int)MathF.Floor(y), bz = (int)MathF.Floor(Position.Z);
        if (World?.GetBlock(bx, by, bz) is not { } block)
            return false;
        if (!IsWater(block))
            return World.IsWaterlogged(bx, by, bz);
        var depth = Fluids.Depth(block);
        return depth >= 8 || y - by < (8 - depth) / 9f || World.GetBlock(bx, by + 1, bz) is { } above && IsWater(above);
    }

    private static bool IsWater(BlockType block) => block.Name is "minecraft:water" or "minecraft:flowing_water";

    private void TickAir()
    {
        var breathing = !UnderWater(EyeY) || _activeEffects.ContainsKey(EffectType.WaterBreathing)
            || _activeEffects.ContainsKey(EffectType.ConduitPower) || _activeEffects.ContainsKey(EffectType.BreathOfTheNautilus);
        if (breathing)
            _air = Math.Min(MaxAir, _air + 5);
        else if (Enchanting.Level(Inventory.Armour[0], "respiration") is var respiration && Random.Shared.Next(respiration + 1) == 0 && --_air <= -20)
        {
            _air = 0;
            HazardDamage(2, DamageSource.Drowning(), armour: false);
        }
        _breathing = breathing;
        ShowAir();
    }

    private static int Bubbles(int air) => (Math.Max(0, air) + 29) / 30;

    private void ShowAir()
    {
        if (Bubbles(_air) == Bubbles(_shownAir) && _breathing == _shownBreathing)
            return;
        (_shownAir, _shownBreathing) = (_air, _breathing);
        Send(DataPacket());
    }

    // --- Blocks touched ---

    private void TouchBlocks()
    {
        var (px, _, pz) = Position;
        var feet = Position.Y - EyeHeight;
        var height = _swimming || _gliding || _crawling ? 0.6f : 1.8f;
        var (amount, source, armour) = (0f, DamageSource.Custom(), true);
        bool wet = false, snow = false, bush = false, lava = false, fire = false;

        void Hurt(float damage, DamageSource by, bool reduced = true)
        {
            if (damage > amount)
                (amount, source, armour) = (damage, by, reduced);
        }

        // Every block the body (0.6 wide) is in; lava only counts well inside its block, as vanilla.
        const float half = 0.29f;
        for (var y = (int)MathF.Floor(feet + 0.01f); y <= (int)MathF.Floor(feet + height - 0.01f); y++)
        for (var x = (int)MathF.Floor(px - half); x <= (int)MathF.Floor(px + half); x++)
        for (var z = (int)MathF.Floor(pz - half); z <= (int)MathF.Floor(pz + half); z++)
        {
            if (World.GetBlock(x, y, z) is not { } block)
                continue;
            if (block.IsAir)
                continue;
            switch (block.Name)
            {
                case "minecraft:water" or "minecraft:flowing_water" or "minecraft:bubble_column":
                    wet = true;
                    break;
                case "minecraft:lava" or "minecraft:flowing_lava":
                    lava |= px + 0.2f > x && px - 0.2f < x + 1 && pz + 0.2f > z && pz - 0.2f < z + 1 && feet + 0.4f < y + 1 && feet + height - 0.4f > y;
                    break;
                case "minecraft:fire":
                    fire = true;
                    Hurt(1, DamageSource.Fire());
                    break;
                case "minecraft:soul_fire":
                    fire = true;
                    Hurt(2, DamageSource.Fire());
                    break;
                case "minecraft:cactus":
                    Hurt(1, DamageSource.Cactus());
                    break;
                case "minecraft:campfire" when Lit(block):
                    Hurt(1, DamageSource.Campfire());
                    break;
                case "minecraft:soul_campfire" when Lit(block):
                    Hurt(2, DamageSource.Campfire());
                    break;
                case "minecraft:sweet_berry_bush":
                    bush |= Convert.ToInt32(block.States.GetValueOrDefault("growth", 0)) > 0;
                    break;
                case "minecraft:wither_rose" when _server.Config.Difficulty != Difficulty.Peaceful && !_activeEffects.ContainsKey(EffectType.Wither):
                    AddEffect(new EffectInstance(EffectType.Wither, 0, 40));
                    break;
                case "minecraft:powder_snow":
                    snow = true;
                    break;
            }
            wet |= !IsWater(block) && World.IsWaterlogged(x, y, z);
        }

        // What it stands on.
        var under = World.GetBlock((int)MathF.Floor(px), (int)MathF.Floor(feet - 0.05f), (int)MathF.Floor(pz))?.Name;
        if (under == "minecraft:cactus")
            Hurt(1, DamageSource.Cactus());
        else if (under == "minecraft:magma" && !Sneaking && Riding is null && Enchanting.Level(Inventory.Armour[3], "frost_walker") == 0)
            Hurt(1, DamageSource.Magma());

        // A bush only pricks who moves in it.
        if (bush && Math.Abs(px - _bushAt.X) + Math.Abs(pz - _bushAt.Z) > 0.003f)
            Hurt(1, DamageSource.SweetBerryBush());
        _bushAt = (px, pz);

        if (lava)
        {
            Hurt(4, DamageSource.Lava());
            Ignite(300, "lava");
        }
        else if (fire)
            Ignite(160, "fire");
        if (wet || snow)
            FireTicks = 0;
        _inFire = lava || fire;

        Freeze(snow);
        if (Suffocating())
            Hurt(1, DamageSource.Suffocation(), reduced: false);
        if (amount > 0)
            HazardDamage(amount, source, armour);

        static bool Lit(BlockType block) => Convert.ToInt32(block.States.GetValueOrDefault("extinguished", 0)) == 0;
    }

    // Powder snow or the Freezing effect: cold builds up for 7 s, then 1 damage every 2 s; fire or any piece of leather armour keeps warm.
    private void Freeze(bool inSnow)
    {
        var cold = (inSnow || _activeEffects.ContainsKey(EffectType.Freezing)) && FireTicks <= 0 && !Inventory.Armour.Slots.Any(p => p?.Type.Name.StartsWith("minecraft:leather_") == true);
        var freezing = cold ? Math.Min(FreezeTicks, _freezing + HazardInterval) : Math.Max(0, _freezing - 2 * HazardInterval);
        ShowFreezing(freezing);
        if (cold && freezing == FreezeTicks && _hazardTicks % 40 == 0)
            HazardDamage(1, DamageSource.Freezing(), armour: false);
    }

    private void ShowFreezing(int freezing)
    {
        if (freezing == _freezing)
            return;
        _freezing = freezing;
        Send(EntityPackets.SetFloat(EntityId, EntityPackets.KeyFreezing, freezing / (float)FreezeTicks));
        SendVitals(); // the cold slows down (CurrentSpeed)
    }

    // Buried for a second: a full opaque cube at eye height and another at the height of someone crawling. The client
    // crawls by itself where only the head is covered, so nobody is hurt under a slab, in a doorway or a low tunnel.
    // ponytail: custom blocks never suffocate, their box can change with their states.
    private bool Suffocating()
    {
        var buried = Riding is null && FullCubeAt(Position.Y) && FullCubeAt(Position.Y - EyeHeight + LowEyes);
        _buried = buried ? _buried + 1 : 0;
        return _buried > 2;

        bool FullCubeAt(float y) => World.GetBlock((int)MathF.Floor(Position.X), (int)MathF.Floor(y), (int)MathF.Floor(Position.Z)) is { } block
            && Redstone.Conducts(block) && CustomBlockRegistry.Get(block.Name) is null;
    }
}
