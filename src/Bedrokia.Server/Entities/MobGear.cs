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
    /// <summary>Its armour or harness. Dropped when it dies.</summary>
    public ItemStack? Body { get; internal set; }

    internal byte[] BodyPacket() => InventoryPackets.MobArmorEquipment(EntityId, body: Body);

    // What its rider's keys ask: forward (1, -1), up (1).
    internal float DriveForward, DriveUp;
}

// What players put on animals: horse, nautilus and wolf armour, harnesses. Facts from minecraft.wiki.
public sealed partial class MobManager
{
    private const double RideSpeed = 0.2;

    /// <summary>Mounts that fly or swim where their rider looks.</summary>
    internal static bool SteeredByLook(MobKind kind) => kind == MobKind.HappyGhast || kind == MobKind.Nautilus || kind == MobKind.ZombieNautilus;

    /// <summary>The armour or harness this mob wears, by item name.</summary>
    private static bool Wears(Mob mob, string item) =>
        mob.Kind == MobKind.Horse || mob.Kind == MobKind.ZombieHorse ? item.EndsWith("_horse_armor")
        : mob.Kind == MobKind.Nautilus || mob.Kind == MobKind.ZombieNautilus ? item.EndsWith("_nautilus_armor")
        : mob.Kind == MobKind.Wolf ? item == "minecraft:wolf_armor"
        : mob.Kind == MobKind.HappyGhast && item.EndsWith("_harness");

    // Puts gear on, repairs a wolf's armour, takes gear off with shears; a harnessed ghast is then ridden.
    private bool InteractGear(BedrockConnection player, Mob mob, string? name, bool creative)
    {
        if (mob.Baby)
            return false;
        var mine = mob.Owner is null || mob.Owner == OwnerKey(player);
        if (name is not null && mob.Body is null && mine && Wears(mob, name) && (mob.Tamed || mob.Saddled || mob.Kind != MobKind.Wolf && mob.Kind != MobKind.Horse))
        {
            Wear(player.HeldItem!.Split(1));
            Use();
            server.PlaySound(mob.Kind == MobKind.HappyGhast ? "mob.happy_ghast.harness_equip" : "armor.equip_generic", mob.X, mob.Y, mob.Z, mob.World);
            return true;
        }
        if (DropRules.IsTool(name, "shears") && mine && mob.Rider is null && (mob.Body is not null || mob.Saddled))
        {
            var taken = mob.Body ?? ItemStack.Of("saddle")!;
            if (mob.Body is not null)
                Wear(null);
            else
                mob.Saddled = false;
            Broadcast(mob, mob.DataPacket());
            server.DropItem(taken, (float)mob.X, (float)mob.Y + mob.Height, (float)mob.Z, world: mob.World);
            player.WearHeld(1);
            return true;
        }
        if (name == "minecraft:armadillo_scute" && mine && mob.Kind == MobKind.Wolf && mob.Body is { Damage: > 0 } worn)
        {
            Wear(worn.WithDamage(Math.Max(0, worn.Damage - worn.MaxDurability / 8)));
            Use();
            return true;
        }
        return mob.Kind == MobKind.HappyGhast && mob.Body is not null && mob.Rider is null && !player.Sneaking && name != "minecraft:name_tag" && !Eats(mob.Kind, player.HeldItem)
               && server.Vehicles.Mount(player, mob);

        void Wear(ItemStack? body)
        {
            mob.Body = body;
            mob.Persistent = true;
            Broadcast(mob, mob.BodyPacket());
        }
        void Use()
        {
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
        }
    }

    // What is left of the damage under its armour: 4 % less per point; a wolf's armour takes all of it and wears out.
    private float ThroughArmour(Mob mob, float amount, DamageSource source)
    {
        if (mob.Body is not { } body || amount <= 0
            || source.Cause is not (DamageCause.EntityAttack or DamageCause.PlayerAttack or DamageCause.Projectile or DamageCause.Explosion))
            return amount;
        var name = body.Type.Name["minecraft:".Length..];
        if (name == "wolf_armor")
        {
            var damage = body.Damage + (int)Math.Ceiling(amount);
            mob.Body = damage >= body.MaxDurability ? null : body.WithDamage(damage);
            Broadcast(mob, mob.BodyPacket());
            if (mob.Body is null)
                server.PlaySound("random.break", mob.X, mob.Y, mob.Z, mob.World);
            return 0;
        }
        var points = name.Split('_')[0] switch { "leather" => 3, "copper" => 4, "iron" => 5, "golden" => 7, "diamond" => 11, "netherite" => 19, _ => 0 };
        return amount * (1 - points / 25f);
    }

    // ponytail: the server moves it, one passenger only; the client predicting the flight (and four seats) needs the seats of SetActorData.
    private void RideByLook(Mob mob, BedrockConnection rider)
    {
        var water = mob.Kind != MobKind.HappyGhast;
        if (mob.DriveForward == 0 && mob.DriveUp == 0 || water && (!mob.Saddled || !WaterAt(mob.World!, mob.X, mob.Y, mob.Z)))
        {
            mob.Vx *= 0.8;
            mob.Vz *= 0.8;
            mob.Vy = water ? mob.Vy : mob.Vy * 0.8;
            return;
        }
        double yaw = rider.Yaw * Math.PI / 180, pitch = rider.Pitch * Math.PI / 180, forward = Math.Sign(mob.DriveForward);
        HeadTo(mob, mob.X - Math.Sin(yaw) * Math.Cos(pitch) * forward * 8, mob.Y - Math.Sin(pitch) * forward * 8 + mob.DriveUp * 4,
            mob.Z + Math.Cos(yaw) * Math.Cos(pitch) * forward * 8, forward < 0 ? RideSpeed / 2 : RideSpeed, water, look: false);
        mob.Yaw = rider.Yaw;
    }
}
