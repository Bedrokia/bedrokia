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

/// <summary>A thrown snowball, egg, ender pearl or splash potion, or an arrow or fireball shot by a mob.</summary>
public sealed class Projectile
{
    internal Projectile(long entityId, string identifier, World world, BedrockConnection? owner, Vector3 position, Vector3 velocity, short potion)
    {
        EntityId = entityId;
        Identifier = identifier;
        World = world;
        Owner = owner;
        Position = position;
        Velocity = velocity;
        Potion = potion;
    }

    public long EntityId { get; }
    public string Identifier { get; }
    public World World { get; }
    public BedrockConnection? Owner { get; }
    public Vector3 Position { get; internal set; }
    public Vector3 Velocity { get; internal set; }

    /// <summary>The potion id (item meta) of a splash potion.</summary>
    public short Potion { get; }

    /// <summary>The mob that shot it (skeleton arrow, ghast or blaze fireball), or null.</summary>
    public Mob? Shooter { get; internal init; }

    /// <summary>Damage done to what it hits (arrows, tridents, small fireballs).</summary>
    public float Damage { get; internal init; }

    /// <summary>The item it is (a thrown trident), stuck or brought back where it lands.</summary>
    public ItemStack? Item { get; internal init; }

    /// <summary>Punch level (extra knockback) and Flame (sets on fire) of the bow that shot it.</summary>
    public int Punch { get; internal init; }
    public int PunchLevel { get => Punch; init => Punch = value; }
    public int PowerLevel { get; internal init; }
    public bool Flame { get; internal init; }

    /// <summary>Piercing level: how many players or mobs it goes through, and those it already went through.</summary>
    internal int Piercing { get; init; }
    internal readonly HashSet<object> Pierced = [];

    /// <summary>An arrow or trident that can be picked up where it lands (not from Infinity or creative).</summary>
    public bool Pickup { get; internal init; }

    /// <summary>The plugin's throwable it is (<see cref="ProjectileManager.RegisterThrowable"/>), or null.</summary>
    public ThrowableType? Type { get; internal init; }

    // Fishing hook: ticks until a fish bites, then ticks the bite lasts.
    internal int HookWait = -1, BiteTicks;

    internal int Ticks;

    /// <summary>The players near enough to see it: only they get its packets.</summary>
    internal readonly HashSet<BedrockConnection> Viewers = [];

    /// <summary>The block this arrow or trident is stuck in, or null while it flies.</summary>
    internal (int X, int Y, int Z)? StuckIn;
    internal (float Pitch, float Yaw) StuckAngles;

    /// <summary>Its block is gone: it only falls, and hurts nobody.</summary>
    internal bool Loose;

    /// <summary>The breeze that sent it back: it does not touch it again.</summary>
    internal Mob? DeflectedBy;
    /// <summary>The player a shulker bullet follows, or null.</summary>
    public BedrockConnection? Target { get; internal set; }
}

/// <summary>
/// A throwable of a plugin (a grenade, a sticky bomb, a magic orb...): the item thrown with a right click becomes the
/// entity <see cref="Entity"/>, whose look comes from the resource pack (entity/&lt;name&gt;.entity.json: geometry,
/// texture, animations). Give the item <c>WithThrowable()</c> so the client swings the arm.
/// </summary>
public sealed class ThrowableType
{
    /// <summary>The custom entity, e.g. "antafac:grenade".</summary>
    public required string Entity { get; init; }

    /// <summary>Blocks per tick when thrown (1.5 is a snowball).</summary>
    public float Speed { get; init; } = 1.5f;

    /// <summary>Blocks per tick lost each tick (0.03 is a snowball, 0 flies straight).</summary>
    public float Gravity { get; init; } = 0.03f;

    /// <summary>Damage to the player or mob hit (0: only the knockback, like a snowball).</summary>
    public float Damage { get; init; }

    /// <summary>Hitbox width and height of the entity.</summary>
    public float Size { get; init; } = 0.25f;

    /// <summary>Called where it lands or hits (explode, teleport, give an effect...), after the damage.</summary>
    public Action<ProjectileHit>? OnHit { get; init; }
}

/// <summary>Where a <see cref="ThrowableType"/> landed: the player or mob it hit, or neither (a block).</summary>
public sealed record ProjectileHit(Projectile Projectile, Vector3 At, BedrockConnection? Player, Mob? Mob);

/// <summary>
/// Projectiles (<see cref="BedrokiaServer.Projectiles"/>): players throw snowballs, eggs, ender pearls and splash
/// potions with a right click, plugins with <see cref="Launch"/>; skeletons shoot arrows, ghasts fireballs (they explode)
/// and blazes small fireballs (<see cref="Shoot"/>). Gravity and drag as vanilla: throwables 0.03, arrows 0.05,
/// fireballs none; drag 0.01 (figures of Mojang's public bedrock-samples). Arrows and tridents stay stuck in blocks for a minute.
/// ponytail: a player's trident drops as an item when it hits someone or after its minute, so that none is lost.
/// </summary>
public sealed class ProjectileManager(BedrokiaServer server)
{
    public const string Snowball = "minecraft:snowball", Egg = "minecraft:egg", EnderPearl = "minecraft:ender_pearl",
        SplashPotion = "minecraft:splash_potion", Arrow = "minecraft:arrow", Fireball = "minecraft:fireball",
        SmallFireball = "minecraft:small_fireball", Trident = "minecraft:thrown_trident", FishingHook = "minecraft:fishing_hook",
        XpBottle = "minecraft:xp_bottle", WindCharge = "minecraft:wind_charge_projectile", LingeringPotion = "minecraft:lingering_potion",
        BreezeWindCharge = "minecraft:breeze_wind_charge_projectile",
        WitherSkull = "minecraft:wither_skull", BlueWitherSkull = "minecraft:wither_skull_dangerous",
        IceBall = "minecraft:ice_ball",
        ShulkerBullet = "minecraft:shulker_bullet", DragonFireball = "minecraft:dragon_fireball";

    // Fly straight: no gravity, no drag.
    private static bool Floats(string identifier) => identifier is Fireball or SmallFireball or WitherSkull or BlueWitherSkull or ShulkerBullet or DragonFireball or BreezeWindCharge or WindCharge;

    private const float Gravity = 0.03f, ArrowGravity = 0.05f, PotionGravity = 0.05f, PearlGravity = 0.025f, TridentGravity = 0.1f, PotionThrowSpeed = 0.5f, Drag = 0.99f, SplashRadius = 4;
    private const int MaxTicks = 1200;

    private readonly List<Projectile> _projectiles = [];
    internal bool Hitting;

    public IReadOnlyList<Projectile> All => _projectiles;

    private static readonly Dictionary<string, ThrowableType> Throwables = [];

    /// <summary>
    /// Makes <paramref name="itemId"/> throwable with a right click, as <paramref name="type"/>; its entity is made
    /// known to the clients. Call it when the plugin loads (the clients learn the entities when they join).
    /// </summary>
    public static void RegisterThrowable(string itemId, ThrowableType type)
    {
        Throwables[itemId] = type;
        ActorIdentifiers.Register(type.Entity);
    }

    /// <summary>True for the items a right click throws.</summary>
    public static bool IsThrowable(ItemStack? item) => item is not null && Throwables.ContainsKey(item.Type.Name) || item?.Type.Name is Snowball or IceBall or Egg or EnderPearl or SplashPotion or LingeringPotion
        or "minecraft:experience_bottle" or "minecraft:wind_charge";

    /// <summary>
    /// Throws a projectile from the player's eyes where they look; <paramref name="speed"/> 1.5 is a hand throw
    /// (0.5 for splash and lingering potions, as vanilla and PocketMine: pot PvP throws them at the feet).
    /// Returns null when a plugin cancelled <see cref="ServerEvents.ProjectileLaunch"/>.
    /// </summary>
    public Projectile? Launch(BedrockConnection player, string identifier, float? speed = null, short potion = 0,
        int power = 0, int punch = 0, bool flame = false)
    {
        var custom = Throwables.GetValueOrDefault(identifier);
        if (custom is not null)
            identifier = custom.Entity;
        var finalSpeed = speed ?? custom?.Speed ?? (Lobbed(identifier) ? PotionThrowSpeed : 1.5f);
        if (server.Events.HasProjectileLaunch)
        {
            var launch = new ProjectileLaunchEvent(player, identifier, finalSpeed);
            if (!server.Events.OnProjectileLaunch(launch))
                return null;
            finalSpeed = launch.Force;
        }
        identifier = identifier switch { "minecraft:experience_bottle" => XpBottle, "minecraft:wind_charge" => WindCharge, _ => identifier };
        var projectile = Add(new Projectile(server.NextEntityId(), identifier, player.World, player,
            new Vector3(player.Position.X, player.Position.Y - 0.1f, player.Position.Z), (Lobbed(identifier) ? Lob(player) : Look(player)) * finalSpeed, potion)
        {
            Type = custom,
            Damage = custom?.Damage ?? (identifier == Arrow ? MathF.Ceiling((2 + (power > 0 ? power * 0.5f + 0.5f : 0)) * finalSpeed) : 0),
            PowerLevel = power,
            Punch = punch,
            Flame = flame,
        });
        server.PlaySound("random.bow", player.Position.X, player.Position.Y, player.Position.Z, player.World, 0.5f, 0.4f);
        return projectile;
    }

    /// <summary>A projectile from anywhere (a dispenser, a trap...), with its velocity in blocks per tick.</summary>
    public Projectile Spawn(string identifier, World world, Vector3 position, Vector3 velocity, BedrockConnection? owner = null, short potion = 0,
        ThrowableType? type = null, int power = 0, int punch = 0, bool flame = false, float damage = 0, bool pickup = false) =>
        Add(new Projectile(server.NextEntityId(), type?.Entity ?? identifier, world, owner, position, velocity, potion)
        {
            Type = type,
            PowerLevel = power,
            Punch = punch,
            Flame = flame,
            Damage = damage,
            Pickup = pickup,
        });

    private static Vector3 Look(BedrockConnection player, float yawOffset = 0)
    {
        var yaw = (player.Yaw + yawOffset) * MathF.PI / 180;
        var pitch = player.Pitch * MathF.PI / 180;
        return new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
    }

    // Potions and experience bottles leave 20 degrees above the look ("angle_offset"), but straight down at one's feet.
    private static bool Lobbed(string identifier) => identifier is SplashPotion or LingeringPotion or XpBottle or "minecraft:experience_bottle";

    private static Vector3 Lob(BedrockConnection player)
    {
        var look = Look(player);
        return Vector3.Normalize(look with { Y = -MathF.Sin((player.Pitch - 20) * MathF.PI / 180) });
    }

    /// <summary>Pitch and yaw of a projectile for the client: not those of a mob (Dragonfly, MIT, entity/projectile.go).</summary>
    internal static (float Pitch, float Yaw) Angles(Vector3 v) =>
        (MathF.Atan2(v.Y, MathF.Sqrt(v.X * v.X + v.Z * v.Z)) * 180 / MathF.PI, MathF.Atan2(v.X, v.Z) * 180 / MathF.PI);

    /// <summary>
    /// A player fires where they look: an arrow (bow, crossbow), a trident or a fishing hook, at <paramref name="speed"/>
    /// blocks per tick, <paramref name="yawOffset"/> degrees aside (crossbow Multishot).
    /// </summary>
    public Projectile Fire(BedrockConnection player, string identifier, float speed, float damage, ItemStack? item = null,
        int punch = 0, bool flame = false, bool pickup = false, float yawOffset = 0, short potion = 0, int piercing = 0) =>
        Add(new Projectile(server.NextEntityId(), identifier, player.World,
            player, new Vector3(player.Position.X, player.Position.Y - 0.1f, player.Position.Z), Look(player, yawOffset) * speed, potion)
        {
            Damage = damage, Item = item, Punch = punch, Flame = flame, Pickup = pickup, Piercing = piercing,
        });

    /// <summary>The fishing hook a player has out, or null.</summary>
    public Projectile? HookOf(BedrockConnection player) => _projectiles.FirstOrDefault(p => p.Identifier == FishingHook && p.Owner == player);

    /// <summary>
    /// Reels the hook in: a catch when a fish is biting (fish 85 %, junk 10 %, treasure 5 %, Luck of the Sea helps),
    /// returned with 1-6 experience. Returns true when something was caught.
    /// </summary>
    public bool Reel(Projectile hook)
    {
        var index = _projectiles.IndexOf(hook);
        if (index >= 0)
            Remove(index);
        if (hook.BiteTicks <= 0 || hook.Owner is not { IsInGame: true } angler)
            return false;
        var luck = Enchanting.Level(angler.HeldItem, "luck_of_the_sea");
        var roll = _random.NextDouble();
        var treasure = 0.05 + 0.021 * luck;
        var junk = Math.Max(0, 0.10 - 0.025 * luck);
        string[] table = roll < treasure ? ["name_tag", "saddle", "nautilus_shell", "bow", "fishing_rod", "book"]
            : roll < treasure + junk ? ["bowl", "leather", "leather_boots", "rotten_flesh", "stick", "string", "bone", "ink_sac", "tripwire_hook", "waterlily"]
            : null!;
        var name = table is null
            ? _random.Next(100) switch { < 60 => "cod", < 85 => "salmon", < 87 => "tropical_fish", _ => "pufferfish" }
            : table[_random.Next(table.Length)];
        if (ItemStack.Of(name) is { } caught)
            angler.GiveItem(caught);
        server.DropExperience(1 + _random.Next(6), angler.Position.X, angler.Position.Y - BedrockConnection.EyeHeight, angler.Position.Z, angler.World);
        return true;
    }

    private readonly Random _random = new();

    /// <summary>
    /// A mob shoots: an <see cref="Arrow"/>, a <see cref="Fireball"/> (explodes), a <see cref="SmallFireball"/>, or a
    /// <see cref="SplashPotion"/> of the given <paramref name="potion"/> id (a witch).
    /// </summary>
    public Projectile Shoot(Mob shooter, string identifier, Vector3 position, Vector3 velocity, float damage, short potion = 0) =>
        Add(new Projectile(server.NextEntityId(), identifier, shooter.World!, null, position, velocity, potion) { Shooter = shooter, Damage = damage });

    private Projectile Add(Projectile projectile)
    {
        _projectiles.Add(projectile);
        Sync(projectile);
        return projectile;
    }

    // Shows it to the players who came near, hides it from those who left (the distance of mobs).
    private void Sync(Projectile p)
    {
        p.Viewers.RemoveWhere(v => !v.IsInGame);
        foreach (var player in server.PlayersList)
        {
            if (!player.IsInGame)
                continue;
            float dx = player.Position.X - p.Position.X, dz = player.Position.Z - p.Position.Z;
            var visible = player.World == p.World && dx * dx + dz * dz < MobManager.ViewDistance * MobManager.ViewDistance;
            if (visible && p.Viewers.Add(player))
            {
                var size = p.Type?.Size ?? (p.Identifier == Fireball ? 1f : 0.25f);
                var (pitch, yaw) = p.StuckIn is null ? Angles(p.Velocity) : p.StuckAngles;
                player.Send(EntityPackets.AddActor(p.EntityId, p.Identifier, p.Position.X, p.Position.Y, p.Position.Z, yaw,
                    1, 1, 0, size, size, GravityOf(p) > 0 ? EntityPackets.FlagGravity : 0,
                    variant: p.Identifier == SplashPotion ? p.Potion : null, pitch: pitch));
                player.Send(EntityPackets.Motion(p.EntityId, p.Velocity.X, p.Velocity.Y, p.Velocity.Z));
            }
            else if (!visible && p.Viewers.Remove(player))
                player.Send(Bedrokia.Protocol.Packets.RemoveActor(p.EntityId));
        }
    }

    private static void Broadcast(Projectile p, byte[] packet)
    {
        foreach (var viewer in p.Viewers)
            if (viewer.IsInGame)
                viewer.Send(packet);
    }

    private static float GravityOf(Projectile p) => p.Type?.Gravity ?? p.Identifier switch
    {
        Arrow => ArrowGravity,
        SplashPotion or LingeringPotion or XpBottle => PotionGravity,
        EnderPearl => PearlGravity,
        Trident => TridentGravity,
        _ when Floats(p.Identifier) => 0,
        _ => Gravity,
    };

    internal void Tick()
    {
        for (var i = _projectiles.Count - 1; i >= 0; i--)
        {
            var p = _projectiles[i];
            if (++p.Ticks > MaxTicks || p.Position.Y < Chunk.MinY - 64
                || p.World.LoadedChunk((int)MathF.Floor(p.Position.X) >> 4, (int)MathF.Floor(p.Position.Z) >> 4) is null)
            {
                Remove(i);
                if (p.Item is { } lost)
                    server.DropItem(lost, p.Position.X, p.Position.Y, p.Position.Z, world: p.World);
                continue;
            }
            if (p.Ticks % (p.StuckIn is null ? 2 : 10) == 0)
                Sync(p);
            if (p.StuckIn is { } block)
            {
                if (!BlockPhysics.IsSolid(p.World.GetBlock(block.X, block.Y, block.Z)))
                    (p.StuckIn, p.Loose) = (null, true); // its block is gone: it falls
                else if (p.Pickup && p.Ticks >= 7 && p.Ticks % 4 == 0 && PickedUp(p))
                    Remove(i);
                continue;
            }
            if (p.Identifier == FishingHook && Fish(p))
            {
                Remove(i);
                continue;
            }
            if (p.Target is { IsInGame: true, Dead: false } target && target.World == p.World)
                p.Velocity = MobManager.Steer(p.Position, p.Velocity, target);
            var from = p.Position;
            var to = from + p.Velocity;
            if (FindHit(p, from, to) is { } hit)
            {
                if (p.Identifier == FishingHook)
                {
                    p.Velocity = Vector3.Zero; // the hook rests where it landed
                    continue;
                }
                if (hit.Mob?.Kind == MobKind.Breeze && p.Identifier is not (WindCharge or BreezeWindCharge))
                {
                    Deflect(p, hit.Mob);
                    continue;
                }
                // Loyalty brings a trident back to its thrower.
                var loyal = p.Item is not null && Enchanting.Level(p.Item, "loyalty") > 0 && p.Owner is { IsInGame: true, Dead: false };
                var sticks = p.Identifier is Arrow or Trident && hit.Player is null && hit.Mob is null && !loyal;
                var pierces = p.Pierced.Count < p.Piercing && ((object?)hit.Player ?? hit.Mob) is { } through && p.Pierced.Add(through);
                if (!sticks && !pierces)
                    Remove(i);
                Hitting = true; // endermen dodge what a projectile does, whoever threw it
                OnHit(p, hit.At, hit.Player, hit.Mob);
                Hitting = false;
                if (pierces)
                    p.Position = hit.At;
                else if (sticks)
                    Stick(p, hit.At);
                else if (loyal)
                    p.Owner!.GiveItem(p.Item!);
                else if (p.Item is { } trident)
                {
                    var landed = hit.At - Vector3.Normalize(p.Velocity) * 0.3f;
                    server.DropItem(trident, landed.X, landed.Y, landed.Z, world: p.World);
                }
                continue;
            }
            p.Position = to;
            p.Velocity = Floats(p.Identifier) ? p.Velocity : p.Velocity * (p.Identifier == EnderPearl ? 1 : Drag) - new Vector3(0, GravityOf(p), 0);
            if (p.Ticks % 2 == 0 && p.Viewers.Count > 0)
            {
                var (pitch, yaw) = Angles(p.Velocity);
                Broadcast(p, EntityPackets.MoveAbsolute(p.EntityId, to.X, to.Y, to.Z, pitch, yaw, false));
            }
        }
    }

    // The arrow or trident stays in the block it hit, shaking for a third of a second, for a minute at most.
    private void Stick(Projectile p, Vector3 at)
    {
        const byte eventArrowShake = 39; // gophertunnel actor_event.go (MIT)
        var (pitch, yaw) = Angles(p.Velocity);
        p.StuckAngles = (pitch, yaw);
        p.StuckIn = ((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y), (int)MathF.Floor(at.Z));
        if (p.Velocity != Vector3.Zero) // zero: a block was put where it was already
            p.Position = at - Vector3.Normalize(p.Velocity) * 0.25f; // just out of the block
        p.Velocity = Vector3.Zero;
        p.Ticks = 0;
        Broadcast(p, EntityPackets.Motion(p.EntityId, 0, 0, 0));
        Broadcast(p, EntityPackets.MoveAbsolute(p.EntityId, p.Position.X, p.Position.Y, p.Position.Z, pitch, yaw, true));
        Broadcast(p, EntityPackets.Event(p.EntityId, eventArrowShake, 7));
    }

    private bool PickedUp(Projectile p)
    {
        foreach (var player in server.PlayersList)
        {
            if (p.Item is not null && player != p.Owner && p.Owner is { IsInGame: true })
                continue; // a trident waits for its thrower
            var feet = player.Position.Y - BedrockConnection.EyeHeight;
            if (!player.IsInGame || player.Dead || player.World != p.World || player.GameMode == Core.GameMode.Spectator
                || MathF.Abs(player.Position.X - p.Position.X) > 1.3f || MathF.Abs(player.Position.Z - p.Position.Z) > 1.3f
                || p.Position.Y < feet - 0.5f || p.Position.Y > feet + 2.3f || (p.Item ?? ArrowItem(p.Potion)) is not { } arrow)
                continue;
            var (packets, remaining) = player.Inventory.Add(arrow);
            if (remaining > 0)
                continue; // inventory full
            player.Send([.. packets]);
            Broadcast(p, InventoryPackets.TakeItemActor(p.EntityId, player.EntityId));
            return true;
        }
        return false;
    }

    // A tipped arrow's meta is its potion id + 1.
    private static ItemStack? ArrowItem(short potion) => ItemStack.Of("arrow") is not { } arrow || potion == 0 ? ItemStack.Of("arrow")
        : new ItemStack(arrow.Type, 1, (short)(potion + 1), arrow.BlockRuntimeId, null);

    // A breeze sends what is shot at it back at half speed, a little aside (vanilla: 170 to 190 degrees).
    private void Deflect(Projectile p, Mob breeze)
    {
        p.DeflectedBy = breeze;
        var turn = Matrix4x4.CreateRotationY((_random.NextSingle() * 20 - 10) * MathF.PI / 180);
        p.Velocity = Vector3.Transform(p.Velocity * -0.5f, turn);
        Broadcast(p, EntityPackets.Motion(p.EntityId, p.Velocity.X, p.Velocity.Y, p.Velocity.Z));
        server.PlaySound("mob.breeze.deflect", breeze.X, breeze.Y, breeze.Z, p.World);
    }

    // A fishing hook: in water it floats, waits for a bite, then the fish nibbles for a second. True: remove it.
    private bool Fish(Projectile p)
    {
        if (p.Owner is not { IsInGame: true, Dead: false } owner || owner.World != p.World
            || owner.HeldItem?.Type.Name != "minecraft:fishing_rod"
            || Vector3.Distance(p.Position, new Vector3(owner.Position.X, owner.Position.Y, owner.Position.Z)) > 32)
            return true;
        var block = p.World.GetBlock((int)MathF.Floor(p.Position.X), (int)MathF.Floor(p.Position.Y), (int)MathF.Floor(p.Position.Z));
        if (block?.Name is not ("minecraft:water" or "minecraft:flowing_water"))
            return false;
        p.Velocity = new Vector3(p.Velocity.X * 0.5f, 0.02f, p.Velocity.Z * 0.5f); // floats up to the surface
        if (p.World.GetBlock((int)MathF.Floor(p.Position.X), (int)MathF.Floor(p.Position.Y + 0.3f), (int)MathF.Floor(p.Position.Z)) is { IsAir: true })
            p.Velocity = new Vector3(0, 0, 0);
        if (p.BiteTicks > 0)
        {
            if (--p.BiteTicks == 0)
                p.HookWait = -1; // got away
            return false;
        }
        if (p.HookWait < 0)
            p.HookWait = Math.Max(20, 100 + _random.Next(500) - 100 * Enchanting.Level(owner.HeldItem, "lure"));
        else if (--p.HookWait == 0)
        {
            p.BiteTicks = 20 + _random.Next(20);
            Broadcast(p, EntityPackets.Event(p.EntityId, 14)); // the bobber dips
            server.PlaySound("random.splash", p.Position.X, p.Position.Y, p.Position.Z, p.World, 0.4f);
        }
        return false;
    }

    private readonly List<BedrockConnection> _nearPlayers = [];
    private readonly List<Mob> _nearMobs = [];

    // Walks the segment in quarter blocks: the first solid block, player or mob touched.
    private (Vector3 At, BedrockConnection? Player, Mob? Mob)? FindHit(Projectile p, Vector3 from, Vector3 to)
    {
        // Only those the segment can touch are looked at on each step.
        _nearPlayers.Clear();
        _nearMobs.Clear();
        if (p.Identifier != FishingHook && !p.Loose)
        {
            Vector3 min = Vector3.Min(from, to), max = Vector3.Max(from, to);
            foreach (var player in server.PlayersList)
                if (player.IsInGame && player.World == p.World && !player.Dead && !p.Pierced.Contains(player) && !(player == p.Owner && p.Ticks < 5)
                    && player.Position.X > min.X - 0.5f && player.Position.X < max.X + 0.5f && player.Position.Z > min.Z - 0.5f && player.Position.Z < max.Z + 0.5f)
                    _nearPlayers.Add(player);
            foreach (var mob in server.Mobs.All)
                if (!mob.Dead && mob.World == p.World && (mob != p.Shooter || p.Ticks > 20) && mob != p.DeflectedBy && !p.Pierced.Contains(mob)
                    && mob.X > min.X - mob.Width / 2 - 0.2 && mob.X < max.X + mob.Width / 2 + 0.2 && mob.Z > min.Z - mob.Width / 2 - 0.2 && mob.Z < max.Z + mob.Width / 2 + 0.2)
                    _nearMobs.Add(mob);
        }
        var steps = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / 0.25f));
        for (var s = 1; s <= steps; s++)
        {
            var at = Vector3.Lerp(from, to, (float)s / steps);
            foreach (var player in _nearPlayers)
            {
                var feet = player.Position.Y - BedrockConnection.EyeHeight;
                if (MathF.Abs(at.X - player.Position.X) < 0.45f && MathF.Abs(at.Z - player.Position.Z) < 0.45f && at.Y >= feet && at.Y <= feet + 1.9f)
                    return (at, player, null);
            }
            foreach (var mob in _nearMobs)
                if (Math.Abs(at.X - mob.X) < mob.Width / 2 + 0.15 && Math.Abs(at.Z - mob.Z) < mob.Width / 2 + 0.15
                    && at.Y >= mob.Y && at.Y <= mob.Y + mob.Height)
                    return (at, null, mob);
            // Three points a step: a glass pane or a door is thinner than one.
            for (var part = 2; part >= 0; part--)
            {
                var point = Vector3.Lerp(from, to, (s - part / 3f) / steps);
                if (BlockPhysics.Inside(p.World, point.X, point.Y, point.Z))
                    return (point, null, null);
            }
        }
        return null;
    }

    private void OnHit(Projectile p, Vector3 at, BedrockConnection? player, Mob? mob)
    {
        if (mob is not null && p.Identifier is Arrow or Trident && MobManager.DeflectsArrows(mob))
            mob = null; // it bounces off
        var target = player?.EntityId ?? mob?.EntityId ?? 0;
        if (server.Events.HasProjectileHit
            && !server.Events.OnProjectileHit(new ProjectileHitEvent((ulong)p.EntityId, p.Identifier, (ulong)(p.Owner?.EntityId ?? p.Shooter?.EntityId ?? 0), (ulong)target, at, 0)))
            return;
        if (player is null && mob is null)
        {
            p.World.Redstone?.Hit(at, p.Velocity, p.Identifier is Arrow or Trident);
            server.ProjectileOn(p.World, (int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z), p.Flame || p.Identifier is SmallFireball or Fireball);
        }
        var source = p.Shooter is { } shooter ? DamageSource.EntityAttack(shooter)
            : p.Owner is { } archer ? DamageSource.PlayerAttack(archer) : DamageSource.Custom(p.Identifier);
        if (p.Type is { } type)
        {
            // A plugin's throwable: its damage (knockback even at 0, like a snowball), then what the plugin does.
            if (player is not null && (p.Owner is null || player == p.Owner || server.Config.Pvp))
                player.Damage(type.Damage, p.Position.X, p.Position.Z, source: source);
            if (mob is not null)
                server.Mobs.Damage(mob, type.Damage, (p.Position.X, p.Position.Z), p.Owner, source: source);
            type.OnHit?.Invoke(new ProjectileHit(p, at, player, mob));
            return;
        }
        switch (p.Identifier)
        {
            case Arrow or SmallFireball or Trident:
                var arrowDmg = p.Damage > 0 ? p.Damage : 4f * (1f + 0.25f * (p.PowerLevel + (p.PowerLevel > 0 ? 1 : 0)));
                if (p.Identifier == Trident && (player?.InWater ?? mob is not null && MobManager.IsWet(mob)))
                    arrowDmg += 2.5f * Enchanting.Level(p.Item, "impaling");
                // Players shoot players only with pvp on.
                if (player is not null && (p.Owner is null || server.Config.Pvp))
                {
                    player.Damage(arrowDmg, p.Position.X, p.Position.Z, source: source);
                    if (p.Flame)
                        player.FireTicks = Math.Max(player.FireTicks, 100);
                    if (p.Punch > 0)
                    {
                        var norm = Vector3.Normalize(p.Velocity);
                        player.Send(EntityPackets.Motion(player.EntityId, norm.X * 0.6 * p.Punch, 0.4, norm.Z * 0.6 * p.Punch));
                    }
                }
                if (mob is not null && server.Mobs.Damage(mob, arrowDmg, (p.Position.X, p.Position.Z), p.Owner, knockback: p.Punch, source: source)
                    && (p.Flame || p.Identifier == SmallFireball && mob.Kind != MobKind.Blaze))
                    mob.FireTicks = Math.Max(mob.FireTicks, 100);
                // Tipped arrows give an eighth of the potion's time (and an instant effect as it is).
                if (p.Identifier == Arrow && p.Potion > 0)
                    foreach (var tip in StatusEffects.AllFromPotionMeta(p.Potion))
                    {
                        if (!tip.IsInstant)
                            tip.DurationTicks = Math.Max(1, tip.DurationTicks / 8);
                        if (player is not null && (p.Owner is null || server.Config.Pvp))
                            player.AddEffect(tip, EffectChangeCause.Potion);
                        if (mob is not null)
                            server.Mobs.AddEffect(mob, tip, by: p.Owner);
                    }
                server.PlaySound(p.Identifier == Trident ? "item.trident.hit" : "random.bowhit", at.X, at.Y, at.Z, p.World);
                break;
            case XpBottle:
                server.PlaySound("random.glass", at.X, at.Y, at.Z, p.World);
                server.DropExperience(3 + _random.Next(9), at.X, at.Y, at.Z, p.World);
                break;
            case WindCharge:
                WindBurst(p, at);
                break;
            case BreezeWindCharge:
                player?.Damage(p.Damage, p.Position.X, p.Position.Z, source: source);
                if (mob is not null)
                    server.Mobs.Damage(mob, p.Damage, (p.Position.X, p.Position.Z), source: source);
                WindBurst(p, at, 3);
                break;
            case LingeringPotion:
                Splash(p, at, player, mob, durationFactor: 0.25f);
                break;
            case Fireball:
                player?.Damage(6, p.Position.X, p.Position.Z, source: source);
                server.Explode(at.X, at.Y, at.Z, 1, p.World);
                break;
            case WitherSkull or BlueWitherSkull or ShulkerBullet or DragonFireball:
                server.Mobs.BossProjectileHit(p, at, player, mob);
                break;
            case Snowball or Egg or IceBall:
                // No damage, only the knockback (vanilla); a snowball does 3 to blazes.
                player?.Damage(0, p.Position.X, p.Position.Z, source: p.Owner is { } thrower ? DamageSource.PlayerAttack(thrower) : null);
                if (mob is not null)
                    server.Mobs.Damage(mob, p.Identifier == Snowball && mob.Kind.Id == "minecraft:blaze" ? 3 : 0, (p.Position.X, p.Position.Z), p.Owner, source: source);
                // An egg hatches a chick one time in eight, as vanilla.
                if (p.Identifier == Egg && _random.Next(8) == 0 && server.Mobs.Spawn(MobKind.Chicken, at.X, at.Y, at.Z, p.World) is { } chick)
                {
                    chick.Baby = true;
                    chick.AgeTicks = -24000;
                }
                break;
            case EnderPearl:
                if (p.Owner is { IsInGame: true, Dead: false } owner && owner.World == p.World)
                {
                    var back = at - Vector3.Normalize(p.Velocity) * 0.5f; // not inside the block it hit
                    owner.Teleport(back.X, back.Y, back.Z);
                    owner.Damage(5, back.X, back.Z, armour: false, source: DamageSource.Fall());
                }
                break;
            case SplashPotion:
                Splash(p, at, player, mob);
                break;
        }
    }

    // Wind charge: pushes everything around away, players included (a jump boost under one's feet).
    private void WindBurst(Projectile p, Vector3 at, float radius = 2.5f) => WindBurst(p.World, at, radius, p.Identifier == BreezeWindCharge, p.Shooter);

    internal void WindBurst(World world, Vector3 at, float radius, bool breeze, Mob? except)
    {
        server.PlaySound(breeze ? "breeze_wind_charge.burst" : "wind_charge.burst", at.X, at.Y, at.Z, world);
        foreach (var player in server.Players.Where(pl => pl.IsInGame && pl.World == world && !pl.Dead).ToList())
        {
            var offset = new Vector3(player.Position.X, player.Position.Y - BedrockConnection.EyeHeight + 0.9f, player.Position.Z) - at;
            if (offset.Length() > radius)
                continue;
            var push = offset.LengthSquared() < 0.01f ? Vector3.UnitY : Vector3.Normalize(offset);
            player.SetMotion(push.X * 1.1, Math.Max(0.6, push.Y * 1.1), push.Z * 1.1);
        }
        foreach (var mob in server.Mobs.All.Where(m => m.World == world && !m.Dead && m != except))
        {
            var offset = new Vector3((float)mob.X, (float)mob.Y + mob.Height / 2, (float)mob.Z) - at;
            if (offset.Length() > radius)
                continue;
            var push = offset.LengthSquared() < 0.01f ? Vector3.UnitY : Vector3.Normalize(offset);
            (mob.Vx, mob.Vy, mob.Vz) = (push.X * 1.1, Math.Max(0.6, push.Y * 1.1), push.Z * 1.1);
            if (mob.Kind.Movement == MobMovement.Ground)
                mob.OnGround = false;
        }
    }

    private void Splash(Projectile p, Vector3 at, BedrockConnection? hit, Mob? hitMob, float durationFactor = 1)
    {
        var radius = SplashRadius;
        if (server.Events.HasPotionSplash)
        {
            var splash = new PotionSplashEvent((ulong)p.EntityId, p.Potion, at, false, radius);
            if (!server.Events.OnPotionSplash(splash))
                return;
            radius = splash.Radius;
        }
        server.PlaySound("random.glass", at.X, at.Y, at.Z, p.World);
        foreach (var effect in StatusEffects.AllFromPotionMeta(p.Potion))
            Splash(p, at, hit, hitMob, effect, radius, durationFactor);
    }

    private void Splash(Projectile p, Vector3 at, BedrockConnection? hit, Mob? hitMob, EffectInstance effect, float radius, float durationFactor)
    {
        foreach (var mob in server.Mobs.All.Where(m => m.World == p.World && !m.Dead).ToList())
        {
            var distance = Vector3.Distance(at, new Vector3((float)mob.X, (float)mob.Y + mob.Height / 2, (float)mob.Z));
            if (distance > radius && mob != hitMob)
                continue;
            var factor = mob == hitMob ? 1 : 1 - distance / radius;
            var applied = effect.Clone();
            if (!applied.IsInstant)
                applied.DurationTicks = Math.Max(1, (int)(applied.DurationTicks * factor * durationFactor));
            server.Mobs.AddEffect(mob, applied, factor, p.Owner);
        }
        foreach (var player in server.Players.Where(pl => pl.IsInGame && pl.World == p.World && !pl.Dead).ToList())
        {
            // PocketMine SplashPotion::onHit: distance to the eyes, the player hit directly gets it all.
            var distance = Vector3.Distance(at, new Vector3(player.Position.X, player.Position.Y, player.Position.Z));
            if (distance > radius && player != hit)
                continue;
            // Closer is stronger: full at the centre, nothing at the edge (an instant heal heals less too).
            var factor = player == hit ? 1 : 1 - distance / radius;
            var applied = effect.Clone();
            if (!applied.IsInstant)
                applied.DurationTicks = Math.Max(1, (int)(applied.DurationTicks * factor * durationFactor));
            player.AddEffect(applied, EffectChangeCause.Potion, potency: factor);
        }
    }

    internal void Forget(World world)
    {
        for (var i = _projectiles.Count - 1; i >= 0; i--)
            if (_projectiles[i].World == world)
                Remove(i);
    }

    private void Remove(int index)
    {
        var p = _projectiles[index];
        _projectiles.RemoveAt(index);
        Broadcast(p, Bedrokia.Protocol.Packets.RemoveActor(p.EntityId));
    }
}
