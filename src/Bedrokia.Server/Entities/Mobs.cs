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

using System.Collections.Frozen;
using Bedrokia.Server.Core;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

/// <summary>How a mob moves: walks, swims (fish, squids, guardians...) or flies (bats, ghasts, phantoms...).</summary>
public enum MobMovement
{
    Ground,
    Swim,
    Fly,
}

/// <summary>A kind of mob with its vanilla (Bedrock) size, health, speed and loot.</summary>
public sealed record MobKind(string Id, float Width, float Height, float MaxHealth, double Speed, bool Hostile, float Damage,
    (string Item, int Min, int Max)[] Loot, bool BurnsInDaylight = false, bool Neutral = false,
    MobMovement Movement = MobMovement.Ground)
{
    /// <summary>Model scale the client applies (cats 0.8, wither skeletons 1.2...); Width and Height are before it.</summary>
    public float Scale { get; init; } = 1;
    public float BabyScale { get; init; } = 0.5f;

    /// <summary>Look or size the client draws (metadata key 2), e.g. 4 for a large slime.</summary>
    public int? Variant { get; init; }

    /// <summary>No fire, lava or burning damage.</summary>
    public bool FireImmune { get; init; }

    /// <summary>Experience for a player's kill.</summary>
    public (int Min, int Max) Experience { get; init; } = Hostile ? (5, 5) : (1, 3);

    /// <summary>Drops only a player's kill gives: chance, plus a bonus per Looting level.</summary>
    public (string Item, double Chance, double Looting)[] RareLoot { get; init; } = [];

    /// <summary>A swimmer that also walks on land (drowned, axolotls).</summary>
    public bool Amphibious => Id is "minecraft:drowned" or "minecraft:axolotl";

    /// <summary>Attacks players on sight (hostile and not neutral). Neutral mobs only attack the player who hit them.</summary>
    public bool Aggressive => Hostile && !Neutral;

    // Animaux passifs
    public static readonly MobKind Cow = new("minecraft:cow", 0.9f, 1.3f, 10, 0.25, false, 0, [("beef", 1, 3), ("leather", 0, 2)]);
    public static readonly MobKind Pig = new("minecraft:pig", 0.9f, 0.9f, 10, 0.25, false, 0, [("porkchop", 1, 3)]);
    public static readonly MobKind Sheep = new("minecraft:sheep", 0.9f, 1.3f, 8, 0.25, false, 0, [("mutton", 1, 2), ("white_wool", 1, 1)]);
    public static readonly MobKind Chicken = new("minecraft:chicken", 0.6f, 0.8f, 4, 0.25, false, 0, [("chicken", 1, 1), ("feather", 0, 2)]);
    public static readonly MobKind Rabbit = new("minecraft:rabbit", 0.8167f, 1.0f, 3, 0.3, false, 0, [("rabbit", 0, 1), ("rabbit_hide", 0, 1)]) { Scale = 0.6f, BabyScale = 0.4f, RareLoot = [("rabbit_foot", 0.1, 0.03)] };
    public static readonly MobKind Horse = new("minecraft:horse", 1.4f, 1.6f, 15, 0.225, false, 0, [("leather", 0, 2)]);
    public static readonly MobKind Donkey = new("minecraft:donkey", 1.4f, 1.6f, 15, 0.175, false, 0, [("leather", 0, 2)]);
    public static readonly MobKind Mule = new("minecraft:mule", 1.4f, 1.6f, 15, 0.175, false, 0, [("leather", 0, 2)]);
    public static readonly MobKind Llama = new("minecraft:llama", 0.9f, 1.87f, 15, 0.25, false, 0, [("leather", 0, 2)], Neutral: true);
    public static readonly MobKind Wolf = new("minecraft:wolf", 0.6f, 0.8f, 8, 0.3, false, 3, [], Neutral: true);
    public static readonly MobKind Cat = new("minecraft:cat", 0.6f, 0.7f, 10, 0.3, false, 0, [("string", 0, 2)]) { Scale = 0.8f, BabyScale = 0.4f };
    public static readonly MobKind Ocelot = new("minecraft:ocelot", 0.6f, 0.7f, 10, 0.3, false, 0, []);
    public static readonly MobKind Parrot = new("minecraft:parrot", 0.5f, 1.0f, 6, 0.4, false, 0, [("feather", 1, 2)], Movement: MobMovement.Fly);
    public static readonly MobKind Bat = new("minecraft:bat", 0.5f, 0.9f, 6, 0.1, false, 0, [], Movement: MobMovement.Fly) { Experience = (0, 0) };
    public static readonly MobKind Mooshroom = new("minecraft:mooshroom", 0.9f, 1.3f, 10, 0.25, false, 0, [("beef", 1, 3), ("leather", 0, 2)]);
    public static readonly MobKind SquidGlow = new("minecraft:glow_squid", 0.8f, 0.8f, 10, 0.2, false, 0, [("glow_ink_sac", 1, 3)], Movement: MobMovement.Swim);
    public static readonly MobKind Squid = new("minecraft:squid", 0.8f, 0.8f, 10, 0.2, false, 0, [("ink_sac", 1, 3)], Movement: MobMovement.Swim);
    public static readonly MobKind Cod = new("minecraft:cod", 0.6f, 0.3f, 3, 0.1, false, 0, [("cod", 1, 1)], Movement: MobMovement.Swim) { RareLoot = [("bone", 0.25, 0.01)] };
    public static readonly MobKind Salmon = new("minecraft:salmon", 0.5f, 0.5f, 3, 0.12, false, 0, [("salmon", 1, 1)], Movement: MobMovement.Swim) { RareLoot = [("bone", 0.25, 0.01)] };
    public static readonly MobKind TropicalFish = new("minecraft:tropicalfish", 0.4f, 0.4f, 3, 0.12, false, 0, [("tropical_fish", 1, 1)], Movement: MobMovement.Swim) { Scale = 1.3f, RareLoot = [("bone", 0.25, 0.01)] };
    public static readonly MobKind Pufferfish = new("minecraft:pufferfish", 0.8f, 0.8f, 3, 0.13, false, 0, [("pufferfish", 1, 1)], Movement: MobMovement.Swim) { Scale = 1.2f, RareLoot = [("bone", 0.25, 0.01)] };
    public static readonly MobKind Dolphin = new("minecraft:dolphin", 0.9f, 0.6f, 10, 0.15, false, 3, [("cod", 0, 1)], Neutral: true, Movement: MobMovement.Swim) { BabyScale = 0.65f };
    public static readonly MobKind Turtle = new("minecraft:turtle", 1.2f, 0.4f, 30, 0.1, false, 0, [("seagrass", 0, 2)]) { BabyScale = 0.16f };
    public static readonly MobKind Panda = new("minecraft:panda", 1.3f, 1.25f, 20, 0.15, false, 2, [("bamboo", 0, 2)], Neutral: true);
    public static readonly MobKind PolarBear = new("minecraft:polar_bear", 1.4f, 1.4f, 30, 0.25, false, 6, [("cod", 0, 2), ("salmon", 0, 2)], Neutral: true);
    public static readonly MobKind Fox = new("minecraft:fox", 0.6f, 0.7f, 10, 0.3, false, 2, []);
    public static readonly MobKind Bee = new("minecraft:bee", 0.55f, 0.5f, 10, 0.3, false, 2, [], Neutral: true, Movement: MobMovement.Fly);
    public static readonly MobKind Strider = new("minecraft:strider", 0.9f, 1.7f, 20, 0.16, false, 0, [("string", 2, 5)]) { FireImmune = true };
    public static readonly MobKind Axolotl = new("minecraft:axolotl", 0.75f, 0.42f, 14, 0.2, false, 2, [], Movement: MobMovement.Swim);
    public static readonly MobKind Goat = new("minecraft:goat", 0.9f, 1.3f, 10, 0.4, false, 2, [], Neutral: true);
    public static readonly MobKind Frog = new("minecraft:frog", 0.5f, 0.55f, 10, 0.1, false, 0, []);
    public static readonly MobKind Tadpole = new("minecraft:tadpole", 0.8f, 0.6f, 6, 0.1, false, 0, [], Movement: MobMovement.Swim) { Experience = (0, 0) };
    public static readonly MobKind Allay = new("minecraft:allay", 0.35f, 0.6f, 20, 0.1, false, 0, [], Movement: MobMovement.Fly) { Experience = (0, 0) };
    public static readonly MobKind Camel = new("minecraft:camel", 1.7f, 2.375f, 32, 0.09, false, 0, []) { BabyScale = 0.45f };
    public static readonly MobKind Sniffer = new("minecraft:sniffer", 1.9f, 1.75f, 14, 0.09, false, 0, []) { BabyScale = 0.45f };
    
    // Villageois et commerce
    public static readonly MobKind Villager = new("minecraft:villager_v2", 0.6f, 1.9f, 20, 0.5, false, 0, []) { Experience = (0, 0) };
    public static readonly MobKind ZombieVillager = new("minecraft:zombie_villager_v2", 0.6f, 1.9f, 20, 0.23, true, 3, [("rotten_flesh", 0, 2)], BurnsInDaylight: true) { RareLoot = [("iron_ingot", 0.0083, 0.0033), ("carrot", 0.0083, 0.0033), ("potato", 0.0083, 0.0033)] };
    public static readonly MobKind WanderingTrader = new("minecraft:wandering_trader", 0.6f, 1.9f, 20, 0.5, false, 0, []) { Experience = (0, 0) };
    
    // Golems
    public static readonly MobKind IronGolem = new("minecraft:iron_golem", 1.4f, 2.9f, 100, 0.25, false, 7, [("iron_ingot", 3, 5), ("poppy", 0, 2)], Neutral: true) { Experience = (0, 0) };
    public static readonly MobKind SnowGolem = new("minecraft:snow_golem", 0.4f, 1.8f, 4, 0.2, false, 0, [("snowball", 0, 15)]) { Experience = (0, 0) };
    
    // Monstres hostiles - Overworld
    public static readonly MobKind Zombie = new("minecraft:zombie", 0.6f, 1.9f, 20, 0.23, true, 3, [("rotten_flesh", 0, 2)], BurnsInDaylight: true) { RareLoot = [("iron_ingot", 0.0083, 0.0033), ("carrot", 0.0083, 0.0033), ("potato", 0.0083, 0.0033)] };
    public static readonly MobKind Husk = new("minecraft:husk", 0.6f, 1.9f, 20, 0.23, true, 3, [("rotten_flesh", 0, 2)], BurnsInDaylight: false) { Variant = 2, RareLoot = [("iron_ingot", 0.0083, 0.0033), ("carrot", 0.0083, 0.0033), ("potato", 0.0083, 0.0033)] };
    public static readonly MobKind Drowned = new("minecraft:drowned", 0.6f, 1.9f, 20, 0.23, true, 3, [("rotten_flesh", 0, 2)], Movement: MobMovement.Swim) { RareLoot = [("copper_ingot", 0.11, 0.02)] };
    public static readonly MobKind Skeleton = new("minecraft:skeleton", 0.6f, 1.9f, 20, 0.25, true, 3, [("bone", 0, 2), ("arrow", 0, 2)], BurnsInDaylight: true);
    public static readonly MobKind Stray = new("minecraft:stray", 0.6f, 1.9f, 20, 0.25, true, 3, [("bone", 0, 2), ("arrow", 0, 2)], BurnsInDaylight: true);
    public static readonly MobKind Creeper = new("minecraft:creeper", 0.6f, 1.8f, 20, 0.2, true, 0, [("gunpowder", 0, 2)]);
    public static readonly MobKind Spider = new("minecraft:spider", 1.4f, 0.9f, 16, 0.3, true, 2, [("string", 0, 2), ("spider_eye", 0, 1)]);
    public static readonly MobKind CaveSpider = new("minecraft:cave_spider", 0.7f, 0.5f, 12, 0.3, true, 2, [("string", 0, 2), ("spider_eye", 0, 1)]);
    public static readonly MobKind Enderman = new("minecraft:enderman", 0.6f, 2.9f, 40, 0.3, true, 7, [("ender_pearl", 0, 1)], Neutral: true);
    public static readonly MobKind Witch = new("minecraft:witch", 0.6f, 1.9f, 26, 0.25, true, 0, [("glowstone_dust", 0, 2), ("sugar", 0, 2), ("redstone", 4, 8), ("spider_eye", 0, 2)]);
    public static readonly MobKind Slime = new("minecraft:slime", 2.08f, 2.08f, 16, 0.2, true, 4, [("slime_ball", 0, 2)]) { Variant = 4, Experience = (4, 4) };
    public static readonly MobKind Phantom = new("minecraft:phantom", 0.9f, 0.5f, 20, 0.2, true, 6, [("phantom_membrane", 0, 1)], BurnsInDaylight: true, Movement: MobMovement.Fly);
    public static readonly MobKind Silverfish = new("minecraft:silverfish", 0.4f, 0.3f, 8, 0.25, true, 1, []);
    public static readonly MobKind Endermite = new("minecraft:endermite", 0.4f, 0.3f, 8, 0.25, true, 2, []) { Experience = (3, 3) };
    public static readonly MobKind Guardian = new("minecraft:guardian", 0.85f, 0.85f, 30, 0.12, true, 6, [("prismarine_shard", 0, 2), ("prismarine_crystals", 0, 1), ("cod", 0, 1)], Movement: MobMovement.Swim) { Experience = (10, 10) };
    public static readonly MobKind ElderGuardian = new("minecraft:elder_guardian", 1.99f, 1.99f, 80, 0.3, true, 8, [("prismarine_shard", 0, 2), ("prismarine_crystals", 0, 1), ("cod", 0, 1)], Movement: MobMovement.Swim) { Experience = (10, 10), RareLoot = [("wet_sponge", 1, 0)] };
    public static readonly MobKind Shulker = new("minecraft:shulker", 1.0f, 1.0f, 30, 0.0, true, 4, [("shulker_shell", 0, 1)]) { FireImmune = true };
    public static readonly MobKind Vindicator = new("minecraft:vindicator", 0.6f, 1.9f, 24, 0.35, true, 8, [("emerald", 0, 1)]);
    public static readonly MobKind Evoker = new("minecraft:evocation_illager", 0.6f, 1.9f, 24, 0.5, true, 6, [("totem_of_undying", 1, 1), ("emerald", 0, 1)]) { Experience = (10, 10) };
    public static readonly MobKind Pillager = new("minecraft:pillager", 0.6f, 1.9f, 24, 0.35, true, 3, [("arrow", 0, 2)]);
    public static readonly MobKind Ravager = new("minecraft:ravager", 1.95f, 2.2f, 100, 0.3, true, 12, []) { Experience = (20, 20), RareLoot = [("saddle", 1, 0)] };
    public static readonly MobKind Vex = new("minecraft:vex", 0.4f, 0.8f, 14, 0.4, true, 3, [], Movement: MobMovement.Fly) { FireImmune = true };
    public static readonly MobKind Warden = new("minecraft:warden", 0.9f, 2.9f, 500, 0.3, true, 30, [("sculk_catalyst", 1, 1)]) { FireImmune = true };
    
    // Monstres hostiles - Nether
    public static readonly MobKind Ghast = new("minecraft:ghast", 4.02f, 4.0f, 10, 0.2, true, 0, [("ghast_tear", 0, 1), ("gunpowder", 0, 2)], Movement: MobMovement.Fly) { FireImmune = true };
    public static readonly MobKind ZombiePigman = new("minecraft:zombie_pigman", 0.6f, 1.9f, 20, 0.23, true, 5, [("rotten_flesh", 0, 1), ("gold_nugget", 0, 1)], Neutral: true) { FireImmune = true, RareLoot = [("gold_ingot", 0.025, 0.01)] };
    public static readonly MobKind Piglin = new("minecraft:piglin", 0.6f, 1.9f, 16, 0.35, true, 5, []) { Variant = 1 };
    public static readonly MobKind PiglinBrute = new("minecraft:piglin_brute", 0.6f, 1.9f, 50, 0.35, true, 7, []) { Variant = 1, Experience = (20, 20) };
    public static readonly MobKind Hoglin = new("minecraft:hoglin", 1.4f, 1.4f, 40, 0.3, true, 6, [("porkchop", 2, 4), ("leather", 0, 1)]);
    public static readonly MobKind Zoglin = new("minecraft:zoglin", 1.4f, 1.4f, 40, 0.25, true, 6, [("rotten_flesh", 1, 3)]) { FireImmune = true };
    public static readonly MobKind Blaze = new("minecraft:blaze", 0.5f, 1.8f, 20, 0.23, true, 6, [("blaze_rod", 0, 1)], Movement: MobMovement.Fly) { FireImmune = true, Experience = (10, 10) };
    public static readonly MobKind MagmaCube = new("minecraft:magma_cube", 2.08f, 2.08f, 16, 0.2, true, 6, [("magma_cream", 0, 1)]) { Variant = 4, Experience = (4, 4), FireImmune = true };
    public static readonly MobKind WitherSkeleton = new("minecraft:wither_skeleton", 0.72f, 2.01f, 20, 0.25, true, 8, [("coal", 0, 1), ("bone", 0, 2)]) { Scale = 1.2f, FireImmune = true, RareLoot = [("wither_skeleton_skull", 0.025, 0.02)] };
    
    // Monstres hostiles - End
    public static readonly MobKind EnderDragon = new("minecraft:ender_dragon", 13.0f, 4.0f, 200, 0.2, true, 10, [], Movement: MobMovement.Fly) { FireImmune = true };
    
    // What heals the dragon; hostile and neutral: neither leashed nor bred, attacks nobody.
    public static readonly MobKind EnderCrystal = new("minecraft:ender_crystal", 2.0f, 2.0f, 1, 0, true, 0, [], Neutral: true, Movement: MobMovement.Fly) { FireImmune = true, Experience = (0, 0) };

    // Boss
    public static readonly MobKind Wither = new("minecraft:wither", 1.0f, 3.0f, 600, 0.25, true, 8, [("nether_star", 1, 1)], Movement: MobMovement.Fly) { FireImmune = true, Experience = (50, 50) };

    // Mobs that share the behaviour of the ones above
    public static readonly MobKind Bogged = new("minecraft:bogged", 0.6f, 1.9f, 16, 0.25, true, 3, [("bone", 0, 2), ("arrow", 0, 2)], BurnsInDaylight: true);
    public static readonly MobKind Parched = new("minecraft:parched", 0.6f, 1.9f, 16, 0.25, true, 2, [("bone", 0, 2), ("arrow", 0, 2)]);
    public static readonly MobKind Armadillo = new("minecraft:armadillo", 0.7f, 0.65f, 12, 0.14, false, 0, []) { BabyScale = 0.6f };
    public static readonly MobKind TraderLlama = new("minecraft:trader_llama", 0.9f, 1.87f, 15, 0.25, false, 0, [("leather", 0, 2)]);
    public static readonly MobKind SkeletonHorse = new("minecraft:skeleton_horse", 1.4f, 1.6f, 15, 0.2, false, 0, [("bone", 0, 2)]);
    public static readonly MobKind ZombieHorse = new("minecraft:zombie_horse", 1.4f, 1.6f, 25, 0.24, false, 0, [("rotten_flesh", 2, 3)], BurnsInDaylight: true);
    public static readonly MobKind CamelHusk = new("minecraft:camel_husk", 1.7f, 2.375f, 32, 0.09, false, 0, [("rotten_flesh", 2, 3)]);
    public static readonly MobKind CopperGolem = new("minecraft:copper_golem", 0.6f, 0.98f, 12, 0.2, false, 0, [("copper_ingot", 1, 3)]) { Experience = (0, 0) };
    public static readonly MobKind HappyGhast = new("minecraft:happy_ghast", 4.0f, 4.0f, 20, 0.016, false, 0, [], Movement: MobMovement.Fly) { BabyScale = 0.2375f };
    public static readonly MobKind Nautilus = new("minecraft:nautilus", 0.875f, 0.95f, 15, 0.07, false, 3, [], Neutral: true, Movement: MobMovement.Swim)
        { RareLoot = [("nautilus_shell", 0.05, 0.01)] };
    public static readonly MobKind ZombieNautilus = new("minecraft:zombie_nautilus", 0.875f, 0.95f, 15, 0.1, false, 3, [("rotten_flesh", 0, 3)], Neutral: true, Movement: MobMovement.Swim);
    public static readonly MobKind Frostbite = new("minecraft:frostbite", 0.6f, 1.9f, 24, 0.21, true, 3, [("rotten_flesh", 0, 2), ("ice_ball", 0, 3)], BurnsInDaylight: true);
    public static readonly MobKind SulfurCube = new("minecraft:sulfur_cube", 0.98f, 0.98f, 8, 0.4, false, 0, []) { Variant = 2, BabyScale = 1, Experience = (1, 2) };

    // The breeze's damage is its wind charge's direct hit.
    public static readonly MobKind Breeze = new("minecraft:breeze", 0.6f, 1.77f, 30, 0.4, true, 1, [("breeze_rod", 1, 2)]) { Experience = (10, 10) };
    public static readonly MobKind Creaking = new("minecraft:creaking", 0.9f, 2.7f, 1, 0.4, true, 3, []) { Experience = (0, 0) };

    public static readonly MobKind[] Passive = [Cow, Pig, Sheep, Chicken, Rabbit, Horse, Donkey, Llama, Mooshroom, Panda, Fox, Bee, Goat, Camel];
    public static readonly MobKind[] HostileKinds = [Zombie, Zombie, Skeleton, Skeleton, Creeper, Spider, Enderman, Witch, Phantom, Husk, Drowned, Stray, CaveSpider];
    
    // Dictionnaire pour trouver les mobs par leur ID
    public static readonly Dictionary<string, MobKind> ById = new()
    {
        ["cow"] = Cow, ["pig"] = Pig, ["sheep"] = Sheep, ["chicken"] = Chicken, ["rabbit"] = Rabbit,
        ["horse"] = Horse, ["donkey"] = Donkey, ["mule"] = Mule, ["llama"] = Llama,
        ["wolf"] = Wolf, ["cat"] = Cat, ["ocelot"] = Ocelot, ["parrot"] = Parrot, ["bat"] = Bat,
        ["mooshroom"] = Mooshroom, ["glow_squid"] = SquidGlow, ["squid"] = Squid,
        ["cod"] = Cod, ["salmon"] = Salmon, ["tropical_fish"] = TropicalFish, ["pufferfish"] = Pufferfish, ["dolphin"] = Dolphin,
        ["turtle"] = Turtle, ["panda"] = Panda, ["polar_bear"] = PolarBear, ["fox"] = Fox,
        ["bee"] = Bee, ["strider"] = Strider, ["axolotl"] = Axolotl, ["goat"] = Goat,
        ["frog"] = Frog, ["tadpole"] = Tadpole, ["allay"] = Allay, ["camel"] = Camel, ["sniffer"] = Sniffer,
        ["villager"] = Villager, ["zombie_villager"] = ZombieVillager, ["wandering_trader"] = WanderingTrader,
        ["iron_golem"] = IronGolem, ["snow_golem"] = SnowGolem,
        ["zombie"] = Zombie, ["husk"] = Husk, ["drowned"] = Drowned,
        ["skeleton"] = Skeleton, ["stray"] = Stray, ["creeper"] = Creeper,
        ["spider"] = Spider, ["cave_spider"] = CaveSpider, ["enderman"] = Enderman,
        ["witch"] = Witch, ["slime"] = Slime, ["phantom"] = Phantom,
        ["silverfish"] = Silverfish, ["endermite"] = Endermite,
        ["guardian"] = Guardian, ["elder_guardian"] = ElderGuardian, ["shulker"] = Shulker,
        ["vindicator"] = Vindicator, ["evoker"] = Evoker, ["pillager"] = Pillager,
        ["ravager"] = Ravager, ["vex"] = Vex, ["warden"] = Warden,
        ["ghast"] = Ghast, ["zombie_pigman"] = ZombiePigman, ["piglin"] = Piglin,
        ["piglin_brute"] = PiglinBrute, ["hoglin"] = Hoglin, ["zoglin"] = Zoglin,
        ["blaze"] = Blaze, ["magma_cube"] = MagmaCube, ["wither_skeleton"] = WitherSkeleton,
        ["ender_dragon"] = EnderDragon, ["ender_crystal"] = EnderCrystal, ["wither"] = Wither,
        ["bogged"] = Bogged, ["parched"] = Parched, ["armadillo"] = Armadillo, ["trader_llama"] = TraderLlama,
        ["skeleton_horse"] = SkeletonHorse, ["zombie_horse"] = ZombieHorse, ["camel_husk"] = CamelHusk, ["copper_golem"] = CopperGolem,
        ["happy_ghast"] = HappyGhast, ["nautilus"] = Nautilus, ["zombie_nautilus"] = ZombieNautilus, ["sulfur_cube"] = SulfurCube, ["frostbite"] = Frostbite,
        ["breeze"] = Breeze, ["creaking"] = Creaking,
    };
}

/// <summary>One mob in the world. Positions are the feet; game thread only.</summary>
public sealed partial class Mob(long entityId, MobKind kind, double x, double y, double z)
{
    public long EntityId { get; } = entityId;
    public MobKind Kind { get; } = kind;

    /// <summary>The world (overworld or Nether) it lives in; null only on a server without a world (tests).</summary>
    public World? World { get; internal set; }

    public double X { get; set; } = x;
    public double Y { get; set; } = y;
    public double Z { get; set; } = z;
    public double Vx, Vy, Vz;
    public float Yaw;

    // The target the clients were told (metadata key 6): skeletons draw their bow at it (0: none).
    internal long ShownTarget;

    /// <summary>Drawing its bow at its target: raised arms for the clients. Its head's pitch (degrees, down is positive).</summary>
    internal bool Aiming;
    internal bool Trident; // a drowned that throws tridents
    internal float Pitch, LastPitch;
    public float Health { get; set; } = kind.MaxHealth;
    public bool OnGround;
    public bool Dead => Health <= 0;

    /// <summary>Wool colour of sheep (0 = white), random at spawn like vanilla.</summary>
    public int? Colour;

    /// <summary>Look drawn at spawn (coat, breed; size of slimes), its markings and second colour (tropical fish).</summary>
    public int? Variant { get; internal set; } = kind.Variant;
    public int? MarkVariant { get; internal set; }
    internal int? Colour2;

    public float MaxHealth { get; internal set; } = kind.MaxHealth;

    /// <summary>Tamed, and by whom (Xbox account, or name when offline). A pet told to sit stays there.</summary>
    public bool Tamed { get; internal set; }
    public string? Owner { get; internal set; }
    public bool Sitting { get; internal set; }

    internal int HopTicks, WetTicks, Temper;
    internal bool Climbing, Following;

    // Spawned underground: counts in the caves' cap. Ticks since it was last hurt.
    internal bool Cave;
    internal int CalmTicks;

    /// <summary>A baby: half size, no loot, grows up after 20 minutes (feeding it speeds that up).</summary>
    public bool Baby { get; internal set; }

    /// <summary>A sheared sheep: no wool until it has eaten grass.</summary>
    public bool Sheared { get; internal set; }

    /// <summary>Name given with a name tag, shown above it; a named mob never despawns.</summary>
    public string? NameTag { get; set; }

    /// <summary>Saddled: a player can ride it (pigs, striders, horses, donkeys, mules, camels).</summary>
    public bool Saddled { get; internal set; }

    /// <summary>The player riding it, or null.</summary>
    public BedrockConnection? Rider { get; internal set; }

    /// <summary>What holds its lead: a player or a <see cref="LeashKnot"/>; null when free.</summary>
    public object? LeashHolder { get; internal set; }

    /// <summary>Kept when its chunk unloads and saved with the world (animals and other non-hostile mobs).</summary>
    public bool Persistent { get; set; }

    internal int HurtTicks, DeathTicks, AttackCooldown, PanicTicks, FuseTicks, WanderTicks;
    internal int AgeTicks; // babies: negative, adult at 0; adults: breeding cooldown
    internal int LoveTicks, EggTicks, AngerTicks, PathTicks, AmbientTicks;
    internal BedrockConnection? LoveCause, AngryAt;
    internal double FallDistance;
    internal (double X, double Z)? WanderTarget;
    internal (double X, double Z)? FleeFrom;
    internal List<(int X, int Y, int Z)>? Path;
    internal (double X, double Y, double Z)? FlyTarget; // flyers and swimmers: where they head
    internal int SwoopTicks, Burst, DryTicks;
    internal double CircleAngle;
    internal int PathIndex;
    internal (int X, int Y, int Z) PathGoal;
    internal bool Burning;
    internal BossState? Boss; // special attacks (MobBosses.cs)
    /// <summary>Ticks left on fire (Fire Aspect, lava, fire).</summary>
    public int FireTicks;
    internal (double X, double Y, double Z, float Yaw) LastSent = (double.NaN, 0, 0, 0);
    internal readonly HashSet<BedrockConnection> Viewers = [];

    private float Scale => Baby ? Kind.BabyScale : Kind.Scale;
    // Slimes: the box of the kind is the large one's. A small sulfur cube has its own box, not a scale.
    private float Size => Kind == MobKind.Slime || Kind == MobKind.MagmaCube ? (Variant ?? 4) / 4f : Kind == MobKind.SulfurCube ? (Variant ?? 2) / 2f : 1;
    public float Width => Kind.Width * Size * Scale;
    public float Height => Kind.Height * Size * Scale;

    // Flying mobs have no gravity: with it the client made them drop between two position updates.
    public long Flags => EntityPackets.FlagHasCollision | (Kind.Movement == MobMovement.Fly ? 0 : EntityPackets.FlagGravity) | EntityPackets.FlagBreathing
                         | (Burning ? EntityPackets.FlagOnFire : 0)
                         | (Boss?.Flags ?? 0)
                         | (Baby && Kind != MobKind.SulfurCube ? EntityPackets.FlagBaby : 0)
                         | (LoveTicks > 0 ? EntityPackets.FlagInLove : 0)
                         | (Sheared ? EntityPackets.FlagSheared : 0)
                         | (FuseTicks > 0 ? EntityPackets.FlagIgnited : 0)
                         | (AngerTicks > 0 ? EntityPackets.FlagAngry : 0)
                         | (Saddled ? EntityPackets.FlagSaddled : 0)
                         | (Tamed ? EntityPackets.FlagTamed : 0)
                         | (Sitting ? EntityPackets.FlagSitting : 0)
                         | (Climbing ? EntityPackets.FlagWallClimbing : 0)
                         | (WetTicks >= 600 || SnowTicks >= MobManager.FreezeTicks ? EntityPackets.FlagShaking : 0)
                         // A saddled horse is tamed and steered by its rider's keys, with the jump bar.
                         | (Saddled && MobManager.ClientSteered(Kind)
                             ? EntityPackets.FlagTamed | EntityPackets.FlagWasdControlled | EntityPackets.FlagCanPowerJump : 0);

    /// <summary>Unique id of what holds the lead (shown as the lead), or null.</summary>
    internal long? LeashHolderId => LeashHolder switch
    {
        BedrockConnection player => player.EntityId,
        LeashKnot knot => knot.EntityId,
        _ => null,
    };

    public byte[] AddPacket() =>
        EntityPackets.AddActor(EntityId, Kind.Id, X, Y, Z, Yaw, Health, MaxHealth, (float)Kind.Speed, Kind.Width * Size, Kind.Height * Size, Flags, Colour,
            variant: Variant, markVariant: MarkVariant, colour2: Colour2, scale: Scale, nameTag: NameTag, leashHolder: LeashHolderId, flagsTwo: FlagsTwo,
            intProperties: Properties);

    private long FlagsTwo => Aiming ? EntityPackets.FlagTwoFacingTargetToRangeAttack : 0;

    // Unscaled box: the client multiplies it by the scale.
    internal byte[] DataPacket() => EntityPackets.SetData(EntityId, Flags, Kind.Width * Size, Kind.Height * Size, Colour, Scale, NameTag, LeashHolderId, variant: Variant,
        markVariant: MarkVariant, colour2: Colour2, flagsTwo: FlagsTwo, intProperties: Properties);
}

/// <summary>A lead tied to a fence: the mobs on it stay around it.</summary>
public sealed class LeashKnot(long entityId, World world, int x, int y, int z)
{
    public long EntityId { get; } = entityId;
    public World World { get; } = world;
    public int X { get; } = x;
    public int Y { get; } = y;
    public int Z { get; } = z;
    internal readonly HashSet<BedrockConnection> Viewers = [];

    public byte[] AddPacket() => EntityPackets.AddActor(EntityId, "minecraft:leash_knot", X + 0.5, Y + 0.25, Z + 0.5, 0, 1, 1, 0, 0.375f, 0.5f, 0);
}

/// <summary>
/// Mobs, vanilla-like: natural spawning (animals on grass by biome; monsters in the dark, at night or in caves, by biome;
/// Nether mobs in the Nether), A* pathfinding, hostile / neutral / passive behaviour, breeding and babies, shearing,
/// milking, eggs, burning in daylight, fall, fire and lava damage, loot (cooked when burning) and despawning.
/// Animals are saved with their world (entities.json). AI rules follow Cuberite's (Apache-2.0) monster behaviour.
/// </summary>
/// <remarks>
/// ponytail: light is approximated from light sources within 14 blocks (walls do not block it); no
/// villager trading, patrols or raids.
/// </remarks>
public sealed partial class MobManager(BedrokiaServer server)
{
    public const int ViewDistance = 80, DespawnDistance = 128;
    private const int ActiveRange = 64, AdultAgeTicks = 24000, BreedCooldownTicks = 6000, LoveTicks = 600, AngerTicks = 600;
    private const int MaxPathNodes = 300;

    // At most this many A* searches a tick: a crowd of mobs chasing at once spread their searches over the next
    // ticks instead of freezing one tick (they keep walking their old path meanwhile).
    private const int PathSearchesPerTick = 6;
    private int _pathSearches;

    private readonly List<Mob> _mobs = [];
    private readonly List<Mob> _mobScratch = [];
    private readonly List<BedrockConnection> _playerScratch = [];
    private readonly Dictionary<World, List<SavedMob>> _dormant = [];
    private readonly Random _random = new();

    private static readonly FrozenDictionary<string, MobKind> ByFullId =
        MobKind.ById.Values.DistinctBy(k => k.Id).Select(k => KeyValuePair.Create(k.Id, k))
            // Ids of worlds saved before these mobs had the ones the client knows.
            .Append(new("minecraft:villager", MobKind.Villager)).Append(new("minecraft:zombie_villager", MobKind.ZombieVillager))
            .ToFrozenDictionary();

    // What each animal eats: breeding (adults), growing up (babies) and following the player holding it.
    private static readonly FrozenDictionary<string, string[]> Food = new Dictionary<string, string[]>
    {
        ["minecraft:cow"] = ["wheat"], ["minecraft:mooshroom"] = ["wheat"], ["minecraft:sheep"] = ["wheat"], ["minecraft:goat"] = ["wheat"],
        ["minecraft:pig"] = ["carrot", "potato", "beetroot"],
        ["minecraft:chicken"] = ["wheat_seeds", "pumpkin_seeds", "melon_seeds", "beetroot_seeds", "torchflower_seeds", "pitcher_pod"],
        ["minecraft:rabbit"] = ["carrot", "golden_carrot", "dandelion"],
        ["minecraft:horse"] = ["golden_apple", "golden_carrot"], ["minecraft:donkey"] = ["golden_apple", "golden_carrot"],
        ["minecraft:llama"] = ["hay_block"], ["minecraft:fox"] = ["sweet_berries", "glow_berries"], ["minecraft:panda"] = ["bamboo"],
        ["minecraft:turtle"] = ["seagrass"], ["minecraft:bee"] = ["dandelion", "poppy", "cornflower", "allium", "oxeye_daisy"],
        ["minecraft:frog"] = ["slime_ball"], ["minecraft:camel"] = ["cactus"], ["minecraft:sniffer"] = ["torchflower_seeds"],
        ["minecraft:cat"] = ["cod", "salmon"],
        ["minecraft:wolf"] = ["porkchop", "cooked_porkchop", "beef", "cooked_beef", "chicken", "cooked_chicken", "mutton", "cooked_mutton",
            "rabbit", "cooked_rabbit", "rotten_flesh"],
        ["minecraft:strider"] = ["warped_fungus"], ["minecraft:hoglin"] = ["crimson_fungus"],
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, string> Cooked = new Dictionary<string, string>
    {
        ["beef"] = "cooked_beef", ["porkchop"] = "cooked_porkchop", ["chicken"] = "cooked_chicken", ["mutton"] = "cooked_mutton",
        ["rabbit"] = "cooked_rabbit", ["cod"] = "cooked_cod", ["salmon"] = "cooked_salmon",
    }.ToFrozenDictionary();

    // Light level of the blocks that emit light (Bedrock values).
    private static readonly FrozenDictionary<string, int> Emission = new Dictionary<string, int>
    {
        ["minecraft:torch"] = 14, ["minecraft:soul_torch"] = 10, ["minecraft:redstone_torch"] = 7, ["minecraft:lantern"] = 15,
        ["minecraft:soul_lantern"] = 10, ["minecraft:glowstone"] = 15, ["minecraft:sea_lantern"] = 15, ["minecraft:lit_pumpkin"] = 15,
        ["minecraft:shroomlight"] = 15, ["minecraft:lava"] = 15, ["minecraft:flowing_lava"] = 15, ["minecraft:fire"] = 15,
        ["minecraft:soul_fire"] = 10, ["minecraft:campfire"] = 15, ["minecraft:soul_campfire"] = 10, ["minecraft:end_rod"] = 14,
        ["minecraft:beacon"] = 15, ["minecraft:lit_redstone_lamp"] = 15, ["minecraft:ochre_froglight"] = 15,
        ["minecraft:verdant_froglight"] = 15, ["minecraft:pearlescent_froglight"] = 15, ["minecraft:conduit"] = 15,
        ["minecraft:lit_furnace"] = 13, ["minecraft:lit_blast_furnace"] = 13, ["minecraft:lit_smoker"] = 13,
        ["minecraft:glow_lichen"] = 7, ["minecraft:crying_obsidian"] = 10, ["minecraft:magma"] = 3, ["minecraft:amethyst_cluster"] = 5,
        ["minecraft:copper_torch"] = 14, ["minecraft:enchanting_table"] = 7, ["minecraft:ender_chest"] = 7,
        // From minecraft-data (MIT).
        ["minecraft:underwater_torch"] = 14, ["minecraft:colored_torch_red"] = 14, ["minecraft:colored_torch_green"] = 14,
        ["minecraft:colored_torch_blue"] = 14, ["minecraft:colored_torch_purple"] = 14, ["minecraft:end_portal"] = 15, ["minecraft:end_gateway"] = 15,
        ["minecraft:portal"] = 11, ["minecraft:cave_vines_body_with_berries"] = 14, ["minecraft:cave_vines_head_with_berries"] = 14,
        ["minecraft:glowingobsidian"] = 13, ["minecraft:lit_redstone_ore"] = 9, ["minecraft:lit_deepslate_redstone_ore"] = 9, ["minecraft:vault"] = 6,
        ["minecraft:sculk_catalyst"] = 6, ["minecraft:ice_crystal"] = 4, ["minecraft:large_amethyst_bud"] = 4, ["minecraft:medium_amethyst_bud"] = 2,
        ["minecraft:small_amethyst_bud"] = 1, ["minecraft:firefly_bush"] = 2, ["minecraft:brown_mushroom"] = 1, ["minecraft:dragon_egg"] = 1,
    }.ToFrozenDictionary();

    private static int LightOf(BlockType block) => block.Name switch
    {
        var n when n.EndsWith("copper_lantern") => 15,
        var n when n.StartsWith("minecraft:light_block_") => int.Parse(n["minecraft:light_block_".Length..]),
        var n when n.EndsWith("copper_bulb") => System.Convert.ToInt32(block.States["lit"]) == 0 ? 0 : n.Contains("exposed") ? 12 : n.Contains("weathered") ? 8 : n.Contains("oxidized") ? 4 : 15,
        var n => Emission.GetValueOrDefault(n),
    };

    // The same by block id, made again when plugins have added blocks.
    private static byte[] _lightById = [];

    internal static byte[] LightById()
    {
        if (_lightById.Length != Blocks.Count)
        {
            var light = new byte[Blocks.Count];
            for (var id = 0; id < light.Length; id++)
                light[id] = (byte)LightOf(Blocks.ById((ushort)id));
            _lightById = light;
        }
        return _lightById;
    }

    /// <summary>A mob kept on disk or while its chunk is unloaded.</summary>
    private sealed record SavedMob(string Kind, double X, double Y, double Z, float Yaw, float Health, int? Colour, bool Baby, int Age, bool Sheared,
        string? NameTag = null, int? Variant = null, int? Mark = null, int? Colour2 = null, float MaxHealth = 0,
        bool Saddled = false, bool Tamed = false, string? Owner = null, bool Sitting = false, int Temper = 0, bool Trident = false,
        MobState? State = null, List<PlayerData.SavedStack>? Carried = null, List<PlayerData.SavedStack>? Body = null);

    public IReadOnlyList<Mob> All => _mobs;

    public Mob? Find(long entityId) => _mobs.FirstOrDefault(m => m.EntityId == entityId && !m.Dead);

    /// <summary>Spawns a mob (null when mobs=off or a plugin cancelled it). Default world: the overworld.</summary>
    public Mob? Spawn(MobKind kind, double x, double y, double z, World? world = null)
    {
        if (!server.Config.Mobs)
            return null;
        var mob = new Mob(server.NextEntityId(), kind, x, y, z)
        {
            Yaw = _random.Next(360),
            World = world ?? server.World,
            Persistent = !kind.Hostile && kind.Movement == MobMovement.Ground,
            EggTicks = 6000 + _random.Next(6000),
            AmbientTicks = 160 + _random.Next(320),
        };
        Dress(mob);

        var spawnEvent = new EntitySpawnEvent(mob, x, y, z);
        if (!server.Events.OnEntitySpawn(spawnEvent))
            return null;

        mob.X = spawnEvent.X;
        mob.Y = spawnEvent.Y;
        mob.Z = spawnEvent.Z;
        if (!StartBoss(mob))
            return null;

        _mobs.Add(mob);
        server.Logger.Debug($"Spawned {kind.Id} #{mob.EntityId} at ({mob.X:0.#}, {mob.Y:0.#}, {mob.Z:0.#}); {_mobs.Count} mobs.");
        return mob;
    }

    public void Tick(long tick)
    {
        _pathSearches = 0;
        if (!server.Config.Mobs)
        {
            // mobs=off: none in the world. Animals are kept on disk and come back when mobs are on again.
            foreach (var mob in _mobs.ToList())
                Sleep(mob);
            return;
        }

        _playerScratch.Clear();
        var allPlayers = server.Players;
        for (var i = 0; i < allPlayers.Count; i++)
            if (allPlayers[i].IsInGame)
                _playerScratch.Add(allPlayers[i]);

        if (tick % 20 == 0)
            foreach (var world in server.Worlds)
                Wake(world);
        // Vanilla: 11 chances in 2000 a tick for each chunk, about one try every 6 ticks around a player.
        foreach (var player in _playerScratch)
            if ((player.EntityId + tick) % 6 == 0)
            {
                TrySpawnNaturally(player.World, player);
                // Phantoms: at night after three days, above a player under the open sky.
                if (server.Config.SpawnMonsters && server.Config.Difficulty != Difficulty.Peaceful && player.World.Dimension == 0
                    && player.World.Time >= 72000 && !Daylight(player.World) && _random.Next(200) == 0
                    && _mobs.Count(m => m.Kind == MobKind.Phantom && m.World == player.World && Distance2(m, player) < CapRange * CapRange) < 3)
                    TrySpawnPhantoms(player.World, player);
            }

        _mobScratch.Clear();
        _mobScratch.AddRange(_mobs);

        for (var mIdx = 0; mIdx < _mobScratch.Count; mIdx++)
        {
            var mob = _mobScratch[mIdx];
            if (mob.World is not { } world)
                continue; // no world (tests): nothing to simulate
            if (mob.Dead)
            {
                if (++mob.DeathTicks >= 20)
                    Remove(mob, EntityDespawnReason.Death);
                continue;
            }

            BedrockConnection? nearest = null;
            var nearestDist2 = double.MaxValue;
            var playersHere = 0;
            for (var pIdx = 0; pIdx < _playerScratch.Count; pIdx++)
            {
                var p = _playerScratch[pIdx];
                if (p.World != world)
                    continue;
                playersHere++;
                if (p.Dead)
                    continue;
                var d2 = Distance2(mob, p);
                if (d2 < nearestDist2)
                {
                    nearestDist2 = d2;
                    nearest = p;
                }
            }

            // Vanilla despawning: monsters far from every player go away, at once beyond 128 blocks, randomly beyond 32.
            if (!mob.Persistent && mob.NameTag is null && playersHere > 0
                && (nearestDist2 > DespawnDistance * DespawnDistance || IsFish(mob.Kind) && nearestDist2 > FishDespawn * FishDespawn || nearestDist2 > 32 * 32 && mob.CalmTicks > 600 && _random.Next(800) == 0))
            {
                Remove(mob, EntityDespawnReason.Distance);
                continue;
            }

            if (world.LoadedChunk((int)Math.Floor(mob.X) >> 4, (int)Math.Floor(mob.Z) >> 4) is null)
            {
                Sleep(mob);
                continue;
            }

            mob.CalmTicks++;
            var active = nearestDist2 <= ActiveRange * ActiveRange;
            if (mob.Rider is { } rider && (!rider.IsInGame || rider.Dead || rider.World != world || rider.Riding != mob))
                mob.Rider = null;
            // A horse, donkey, mule or camel under its rider moves as the rider's client steers it.
            var steered = mob.Rider is not null && mob.Saddled && ClientSteered(mob.Kind);
            if (mob.Rider is { } driver && !steered)
                Ride(mob, driver);
            // Entity Activation Range: full AI within 32 blocks, a quarter of the ticks up to 64, none beyond.
            else if (!steered && active && (nearestDist2 <= 32 * 32 || mob.Kind == MobKind.Wither || mob.Kind == MobKind.EnderDragon || ((tick + mob.EntityId) & 3) == 0))
                Think(mob, nearest, Math.Sqrt(nearestDist2), tick);
            Live(mob, tick);
            if (mob.Kind == MobKind.CopperGolem && !mob.Dead)
                Oxidize(mob);
            if (mob.Kind == MobKind.Villager && (tick + mob.EntityId) % 100 == 0)
                Work(mob);
            if (mob.Kind == MobKind.Piglin)
                Barter(mob, tick);
            if (mob.Kind == MobKind.SulfurCube && !mob.Dead)
                TickCube(mob, tick);
            if (mob.Dead)
                continue;

            // A far mob standing still costs nothing.
            if (!steered && (active || !mob.OnGround || Math.Abs(mob.Vx) + Math.Abs(mob.Vz) > 0.003 || mob.FireTicks > 0))
                Physics(mob, tick);
            if (mob.HurtTicks > 0)
                mob.HurtTicks--;
            if (mob.AttackCooldown > 0)
                mob.AttackCooldown--;
        }

        if (tick % 2 == 0)
        {
            for (var i = 0; i < _mobs.Count; i++)
                Sync(_mobs[i], _playerScratch);
        }
        foreach (var player in _playerScratch)
            player.BallStep = (player.Position.X, player.Position.Z);
        TickKnots(tick);
        TickBossHazards();
    }

    // --- Spawning ---

    private static VanillaBiome? BiomeAt(World world, int x, int z) =>
        world.LoadedChunk(x >> 4, z >> 4) is { } chunk && VanillaBiomes.ById.TryGetValue(chunk.GetBiome(x & 15, z & 15), out var biome)
            ? biome
            : null;

    private static bool Tagged(VanillaBiome? biome, string tag) => biome is not null && biome.Tags.Contains(tag);

    private static bool MonsterGround(BlockType? block) =>
        BlockPhysics.IsSolid(block) && !block!.Name.Contains("glass") && !block.Name.Contains("leaves") && !block.Name.Contains("slab")
        && !block.Name.Contains("stairs") && !block.Name.Contains("fence") && !block.Name.Contains("carpet")
        && block.Name is not ("minecraft:barrier" or "minecraft:magma" or "minecraft:ice");

    /// <summary>
    /// Monsters spawn in the dark: no light source close enough to light the spot (block light 0, 11 in the Nether)
    /// and, in the overworld, no open sky in the daytime.
    /// </summary>
    private static bool Dark(World world, int x, int y, int z, bool night, bool nether)
    {
        if (!nether && !night && SkyAccess(world, x, y, z))
            return false;
        var maxLight = nether ? 11 : 0;
        var light = LightById();
        var reach = 14 - maxLight; // a level of 15 fades below it further
        for (var dx = -reach; dx <= reach; dx++)
        for (var dz = -reach + Math.Abs(dx); dz <= reach - Math.Abs(dx); dz++)
        {
            if (world.LoadedChunk((x + dx) >> 4, (z + dz) >> 4) is not { } chunk)
                continue;
            var left = reach - Math.Abs(dx) - Math.Abs(dz);
            int by = Math.Max(y - left, Chunk.MinY), top = Math.Min(y + left, Chunk.MaxY);
            while (by <= top)
            {
                var section = (by - Chunk.MinY) >> 4;
                var end = Math.Min(top, Chunk.MinY + section * 16 + 15);
                if (chunk.HasLight(section, light)) // most have none: skipped whole
                    for (; by <= end; by++)
                        if (light[chunk.GetBlock((x + dx) & 15, by, (z + dz) & 15).Id] - Math.Abs(dx) - Math.Abs(by - y) - Math.Abs(dz) > maxLight)
                            return false;
                by = end + 1;
            }
        }
        return true;
    }

    private static bool SkyAccess(World world, int x, int y, int z)
    {
        for (var by = y; by < Chunk.MaxY; by++)
            if (world.GetBlock(x, by, z) is { IsAir: false } block && block != Blocks.Water)
                return false;
        return true;
    }

    // First floor at or below startY: a block to stand on and room for the mob's height, no liquid.
    private static int? FindFloor(World world, int x, int startY, int z, int depth, int height)
    {
        for (var y = Math.Min(startY, Chunk.MaxY - height); y > Math.Max(startY - depth, Chunk.MinY + 1); y--)
        {
            if (!BlockPhysics.IsSolid(world.GetBlock(x, y - 1, z)))
                continue;
            var free = true;
            for (var h = 0; h < height && free; h++)
                free = world.GetBlock(x, y + h, z) is { } b && !BlockPhysics.IsSolid(b) && !Fluids.IsLiquid(b);
            if (free)
                return y;
        }
        return null;
    }

    // --- Life: growing up, love, anger, eggs, wool ---

    private void Live(Mob mob, long tick)
    {
        // A lead breaks beyond 10 blocks, or when its holder is gone.
        if (mob.LeashHolder is not null && (HolderPosition(mob) is not var (hx, hy, hz)
                                            || Distance2(mob, hx, hz) + (hy - mob.Y) * (hy - mob.Y) > 10 * 10))
            Unleash(mob, drop: true);
        TickEffects(mob);
        Freeze(mob, tick);
        if (mob.Dead)
            return;
        var changed = false;
        if (mob.Baby)
        {
            if (!mob.Kind.Hostile && !mob.State.GrowthPaused && ++mob.AgeTicks >= 0)
            {
                mob.Baby = false;
                if (mob.Kind == MobKind.SulfurCube)
                    SetCubeSize(mob, small: false);
                mob.AgeTicks = 0;
                changed = true;
            }
        }
        else if (mob.AgeTicks > 0)
            mob.AgeTicks--;

        if (mob.LoveTicks > 0)
        {
            if (--mob.LoveTicks == 0)
                changed = true;
            else if (tick % 10 == 0)
                Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventLoveParticles));
        }
        if (mob.AngerTicks > 0 && --mob.AngerTicks == 0)
        {
            mob.AngryAt = null;
            changed = true;
        }

        if (mob.Kind == MobKind.Chicken && !mob.Baby && --mob.EggTicks <= 0)
        {
            mob.EggTicks = 6000 + _random.Next(6000);
            if (ItemStack.Of("egg") is { } egg)
                server.DropItem(egg, (float)mob.X, (float)mob.Y + 0.3f, (float)mob.Z, world: mob.World);
        }

        // Ambient sound every 8 to 24 seconds (the client picks the mob's own from its sounds.json; none for silent mobs).
        if (--mob.AmbientTicks <= 0)
        {
            if (mob.Viewers.Count > 0)
                Broadcast(mob, EntityPackets.Ambient(mob.Kind.Id, mob.X, mob.Y, mob.Z, mob.Baby, mob.EntityId));
            mob.AmbientTicks = 160 + _random.Next(320);
        }

        // A sheared sheep eats grass now and then, which grows its wool back.
        if (mob.Sheared && mob.OnGround && _random.Next(1000) == 0)
        {
            int bx = (int)Math.Floor(mob.X), by = (int)Math.Floor(mob.Y) - 1, bz = (int)Math.Floor(mob.Z);
            if (mob.World!.GetBlock(bx, by, bz) == Blocks.GrassBlock)
            {
                server.SetBlockAndUpdate(bx, by, bz, Blocks.Dirt, mob.World);
                Broadcast(mob, EntityPackets.Event(mob.EntityId, 10)); // eat grass animation
                if (server.Events.HasSheepRegrowWool)
                {
                    var regrowEv = new SheepRegrowWoolEvent(mob);
                    if (!server.Events.OnSheepRegrowWool(regrowEv)) return;
                }
                mob.Sheared = false;
                changed = true;
            }
        }
        if (changed)
            Broadcast(mob, mob.DataPacket());
    }

    // --- AI ---

    private void Think(Mob mob, BedrockConnection? player, double distance, long tick)
    {
        if (ThinkBoss(mob, player, distance, tick))
            return;
        // The movement attribute is not blocks per tick: vanilla walking speed is about 0.45x it (zombie ~2 m/s).
        var speed = mob.Kind.Speed * 0.45 * EffectSpeed(mob);
        var world = mob.World!;
        var day = world.Dimension == 0 && world.Time % 24000 is < 12500 or > 23500;
        if (Behave(mob, player, distance, speed, day))
            return;
        if (mob.Kind.Movement == MobMovement.Fly)
        {
            ThinkFlying(mob, player, distance, speed, day);
            return;
        }
        if (mob.Kind.Movement == MobMovement.Swim && (InWater(mob) || !mob.Kind.Amphibious))
        {
            ThinkSwimming(mob, player, distance, speed, day);
            return;
        }

        // On a lead: follows what holds it.
        if (HolderPosition(mob) is var (hx, hy, hz))
        {
            var away = Math.Sqrt(Distance2(mob, hx, hz) + (hy - mob.Y) * (hy - mob.Y));
            if (away > 3)
            {
                MoveTowards(mob, hx, hy, hz, speed * (away > 6 ? 1.6 : 1.1), pathfind: true);
                return;
            }
        }

        // A hurt witch now and then drinks a potion of healing (vanilla: 5 % a tick, here about every 10 s).
        if (mob.Kind == MobKind.Witch && mob.Health < mob.MaxHealth && _random.Next(200) == 0)
        {
            mob.Health = Math.Min(mob.MaxHealth, mob.Health + 4);
            server.PlaySound("mob.witch.drink", mob.X, mob.Y, mob.Z, mob.World);
        }
        if (mob.Kind == MobKind.Creaking && HoldCreaking(mob, day))
            return;
        var target = Target(mob, player, distance, day);
        if (target is null && FightMob(mob, speed, tick))
            return;
        ShowTarget(mob, target);
        if (target is not null && mob.Kind == MobKind.Breeze)
        {
            ThinkBreeze(mob, target);
            return;
        }
        if (target is not null)
        {
            var dist = Math.Sqrt(Distance2(mob, target));
            var feetY = target.Position.Y - BedrockConnection.EyeHeight;
            var moving = true;
            if (mob.Kind == MobKind.Skeleton || mob.Kind == MobKind.Stray || mob.Kind == MobKind.Bogged || mob.Kind == MobKind.Parched || mob.Kind == MobKind.Pillager)
            {
                var sees = LineOfSight(mob, target);
                moving = dist > 8 || !sees;
                Aim(mob, target, dist < 15 && sees);
                if (dist < 15 && sees && mob.AttackCooldown == 0 && Math.Abs(feetY - mob.Y) < 6)
                {
                    // Seconds between two arrows (bedrock-samples): 3, 2 in hard; half a second more for the bogged.
                    mob.AttackCooldown = mob.Kind == MobKind.Pillager ? 40
                        : (server.Config.Difficulty == Difficulty.Hard ? 40 : 60) + (mob.Kind == MobKind.Bogged ? 10 : 0);
                    ShootArrow(mob, target);
                }
            }
            else if (mob.Kind == MobKind.Witch)
            {
                // Vanilla RangedAttackGoal(60 ticks, 10 blocks): keeps its distance and throws potions.
                var sees = LineOfSight(mob, target);
                moving = dist > 8 || !sees;
                if (dist < 10 && sees && mob.AttackCooldown == 0)
                {
                    mob.AttackCooldown = 60;
                    ThrowPotion(mob, target, dist);
                }
            }
            else if (mob.Kind == MobKind.Creeper)
            {
                if (dist < 3 && LineOfSight(mob, target))
                {
                    moving = false;
                    if (mob.FuseTicks++ == 0)
                        Broadcast(mob, mob.DataPacket()); // starts swelling
                    if (mob.FuseTicks >= 30)
                    {
                        Explode(mob);
                        return;
                    }
                }
                else if (mob.FuseTicks > 0 && --mob.FuseTicks == 0)
                    Broadcast(mob, mob.DataPacket());
            }
            else if (ThrowsTrident(mob, target, dist) || ThrowIceBall(mob, target, dist))
                moving = false;
            else if (dist < 1.2 + mob.Width && mob.AttackCooldown == 0 && Math.Abs(feetY - mob.Y) < 2)
            {
                mob.AttackCooldown = MeleeCooldown(mob);
                Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventAttack));
                Hit(mob, target, Scaled(mob.Kind.Damage));
            }
            if (moving)
                MoveTowards(mob, target.Position.X, feetY, target.Position.Z, speed, pathfind: true);
            else
                Stop(mob, target.Position.X, target.Position.Z);
            return;
        }
        if (mob.FuseTicks > 0 && --mob.FuseTicks == 0)
            Broadcast(mob, mob.DataPacket());

        if (mob.PanicTicks > 0 && mob.FleeFrom is { } from)
        {
            mob.PanicTicks--;
            MoveTowards(mob, mob.X + (mob.X - from.X), mob.Y, mob.Z + (mob.Z - from.Z), speed * 1.6, pathfind: false);
            return;
        }

        // In love: walk to a partner and breed.
        if (mob.LoveTicks > 0 && FindPartner(mob) is { } partner)
        {
            if (Math.Sqrt(Distance2(mob, partner.X, partner.Z)) < 1.5 + mob.Width)
                Breed(mob, partner);
            else
                MoveTowards(mob, partner.X, partner.Y, partner.Z, speed, pathfind: true);
            return;
        }

        // Animals follow a nearby player holding their food.
        if (player is not null && distance < 8 && !mob.Kind.Hostile && Eats(mob.Kind, player.HeldItem) && (mob.Tamed || mob.Kind != MobKind.Wolf))
        {
            mob.Persistent = true; // tempted: it stays in the world
            if (distance > 2.5)
                MoveTowards(mob, player.Position.X, player.Position.Y - BedrockConnection.EyeHeight, player.Position.Z, speed, pathfind: true);
            else
                Stop(mob, player.Position.X, player.Position.Z);
            return;
        }

        if (--mob.WanderTicks <= 0)
        {
            mob.WanderTicks = 60 + _random.Next(120);
            mob.WanderTarget = _random.Next(3) == 0 ? null : (mob.X + _random.Next(17) - 8, mob.Z + _random.Next(17) - 8);
        }
        if (mob.WanderTarget is { } wander && (Math.Abs(wander.X - mob.X) > 0.5 || Math.Abs(wander.Z - mob.Z) > 0.5))
            MoveTowards(mob, wander.X, mob.Y, wander.Z, speed * 0.6, pathfind: false);
        else
            Stop(mob, null, null);
    }

    // The bow raised at the target or lowered, and the head following it up and down.
    private void Aim(Mob mob, BedrockConnection? target, bool aiming)
    {
        mob.Pitch = target is null ? 0
            : (float)(Math.Atan2(mob.Y + mob.Height * 0.85 - target.Position.Y, Math.Sqrt(Distance2(mob, target))) * 180 / Math.PI);
        if (mob.Aiming == aiming)
            return;
        mob.Aiming = aiming;
        Broadcast(mob, mob.DataPacket());
    }

    // Its target in the metadata: skeletons aim at it (raised arms and drawn bow), guardians draw their beam to it.
    private void ShowTarget(Mob mob, BedrockConnection? target)
    {
        if (target is null)
            Aim(mob, null, false);
        var shown = target?.EntityId ?? 0;
        if (shown == mob.ShownTarget)
            return;
        mob.ShownTarget = shown;
        Broadcast(mob, EntityPackets.SetTarget(mob.EntityId, shown));
    }

    // Who the mob attacks: the player that angered a neutral mob, or the nearest survival player for monsters.
    private BedrockConnection? Target(Mob mob, BedrockConnection? player, double distance, bool day)
    {
        if (mob.AngerTicks > 0 && mob.AngryAt is { IsInGame: true, Dead: false } angry && angry.World == mob.World
            && angry.GameMode is not (GameMode.Creative or GameMode.Spectator) && Distance2(mob, angry) < 32 * 32)
            return angry;
        if (!mob.Kind.Aggressive || player is null || player.GameMode is GameMode.Creative or GameMode.Spectator || distance >= 16)
            return null;
        if (mob.Kind == MobKind.Spider && day && distance >= 4)
            return null; // spiders are neutral in daylight
        if (distance > 4 && mob.Path is null && !LineOfSight(mob, player))
            return null; // does not notice a player behind a wall
        return Allowed(mob, player);
    }

    // The target once the plugins had their say (null: cancelled).
    private BedrockConnection? Allowed(Mob mob, BedrockConnection prey)
    {
        BedrockConnection? player = prey;
        if (server.Events.HasEntityTarget)
        {
            var targetEv = new EntityTargetEvent(mob, player);
            if (!server.Events.OnEntityTarget(targetEv) || targetEv.Target is null)
                return null;
            player = targetEv.Target;
        }
        if (server.Events.HasMobTarget)
        {
            var mobTargetEv = new MobTargetEvent((ulong)mob.EntityId, mob.Kind.Id, (ulong)player.EntityId);
            if (!server.Events.OnMobTarget(mobTargetEv))
                return null;
            if (mobTargetEv.TargetEntityId != (ulong)player.EntityId)
                player = server.Players.FirstOrDefault(p => (ulong)p.EntityId == mobTargetEv.TargetEntityId);
        }
        return player;
    }

    private void Hit(Mob mob, BedrockConnection player, float damage, bool armour = true)
    {
        if (server.Events.HasMobAttack)
        {
            var attackEv = new MobAttackEvent((ulong)mob.EntityId, mob.Kind.Id, (ulong)player.EntityId, damage);
            if (!server.Events.OnMobAttack(attackEv))
                return;
            damage = attackEv.Damage;
        }
        var before = player.Health;
        player.Damage(damage, mob.X, mob.Z, armour, source: DamageSource.EntityAttack(mob));
        if (player.Health < before && !player.Dead)
            Afflict(mob, player);
    }

    private void Stop(Mob mob, double? lookX, double? lookZ)
    {
        mob.Vx *= 0.5;
        mob.Vz *= 0.5;
        mob.Path = null;
        if (lookX is { } lx && lookZ is { } lz)
            mob.Yaw = (float)(Math.Atan2(-(lx - mob.X), lz - mob.Z) * 180 / Math.PI);
    }

    // Walks towards (x, y, z), along an A* path when asked (chasing, joining a partner), else straight on.
    private void MoveTowards(Mob mob, double x, double y, double z, double speed, bool pathfind)
    {
        double gx = x, gz = z;
        if (pathfind)
        {
            var goal = ((int)Math.Floor(x), (int)Math.Floor(y + AlmostFull), (int)Math.Floor(z));
            if ((--mob.PathTicks <= 0
                 || Math.Abs(goal.Item1 - mob.PathGoal.X) + Math.Abs(goal.Item2 - mob.PathGoal.Y) + Math.Abs(goal.Item3 - mob.PathGoal.Z) > 2)
                && _pathSearches++ < PathSearchesPerTick)
            {
                mob.PathTicks = 20;
                mob.PathGoal = goal;
                mob.Path = FindPath(mob, goal);
                mob.PathIndex = 0;
            }
            if (mob.Path is { } path)
            {
                while (mob.PathIndex < path.Count && Math.Abs(path[mob.PathIndex].X + 0.5 - mob.X) < 0.4
                       && Math.Abs(path[mob.PathIndex].Z + 0.5 - mob.Z) < 0.4)
                    mob.PathIndex++;
                if (mob.PathIndex < path.Count)
                    (gx, gz) = (path[mob.PathIndex].X + 0.5, path[mob.PathIndex].Z + 0.5);
            }
        }
        else
            mob.Path = null;

        var dx = gx - mob.X;
        var dz = gz - mob.Z;
        var length = Math.Sqrt(dx * dx + dz * dz);
        if (length < 0.1)
            return;
        mob.Yaw = (float)(Math.Atan2(-dx, dz) * 180 / Math.PI);
        var stepX = dx / length * speed;
        var stepZ = dz / length * speed;
        // Without a path: never walk off a ledge higher than 3 blocks (a path only has safe drops).
        if (mob.Path is null && DropAhead(mob, stepX, stepZ) > 3)
        {
            mob.WanderTarget = null;
            mob.Vx = mob.Vz = 0;
            return;
        }
        mob.Vx = stepX;
        mob.Vz = stepZ;
    }

    /// <summary>
    /// A* over the blocks the mob can stand on: 8 directions, one block up, three blocks down, no lava, fire or
    /// cactus. Returns the best path found within <see cref="MaxPathNodes"/> nodes (towards the goal if unreachable).
    /// </summary>
    private readonly PriorityQueue<(int X, int Y, int Z), double> _pathOpen = new();
    private readonly Dictionary<(int, int, int), double> _pathCost = [];
    private readonly Dictionary<(int, int, int), (int, int, int)> _pathFrom = [];
    private readonly HashSet<(int, int, int)> _pathClosed = [];

    internal List<(int X, int Y, int Z)>? FindPath(Mob mob, (int X, int Y, int Z) goal)
    {
        var world = mob.World!;
        var start = ((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y + AlmostFull), (int)Math.Floor(mob.Z));
        if (Math.Abs(goal.X - start.Item1) + Math.Abs(goal.Z - start.Item3) > 48)
            return null;
        var height = Math.Max(1, (int)Math.Ceiling(mob.Height));

        static double Heuristic((int X, int Y, int Z) a, (int X, int Y, int Z) b)
        {
            int dx = Math.Abs(a.X - b.X), dz = Math.Abs(a.Z - b.Z);
            return Math.Max(dx, dz) + 0.414 * Math.Min(dx, dz) + Math.Abs(a.Y - b.Y);
        }

        // Reused by every search (game thread only).
        var open = _pathOpen;
        var cost = _pathCost;
        var cameFrom = _pathFrom;
        var closed = _pathClosed;
        open.Clear();
        cost.Clear();
        cameFrom.Clear();
        closed.Clear();
        cost[start] = 0;
        open.Enqueue(start, Heuristic(start, goal));
        var best = start;
        var bestH = Heuristic(start, goal);
        var expanded = 0;
        (int X, int Z)[] directions = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

        while (open.TryDequeue(out var node, out _) && expanded < MaxPathNodes)
        {
            if (!closed.Add(node))
                continue; // already expanded through a cheaper way
            expanded++;
            var h = Heuristic(node, goal);
            if (h < bestH)
                (best, bestH) = (node, h);
            if (Math.Abs(node.X - goal.X) <= 1 && Math.Abs(node.Z - goal.Z) <= 1 && Math.Abs(node.Y - goal.Y) <= 1)
            {
                best = node;
                break;
            }
            foreach (var (ddx, ddz) in directions)
            {
                int nx = node.X + ddx, nz = node.Z + ddz;
                var diagonal = ddx != 0 && ddz != 0;
                // No cutting corners: both sides of a diagonal step must be free.
                if (diagonal && (!Passable(world, node.X + ddx, node.Y, node.Z, height) || !Passable(world, node.X, node.Y, node.Z + ddz, height)))
                    continue;
                int? ny = null;
                foreach (var dy in (ReadOnlySpan<int>)[0, 1, -1, -2, -3])
                {
                    var y = node.Y + dy;
                    if (dy == 1 && !Passable(world, node.X, node.Y + height, node.Z, 1))
                        continue; // no room to jump
                    if (dy < 0 && !Passable(world, nx, y + 1, nz, -dy + height - 1))
                        break; // the drop is blocked
                    if (Standable(world, nx, y, nz, height))
                    {
                        ny = y;
                        break;
                    }
                }
                if (ny is not { } stepY)
                    continue;
                var next = (nx, stepY, nz);
                if (closed.Contains(next) || Math.Abs(nx - start.Item1) + Math.Abs(nz - start.Item3) > 40)
                    continue;
                var stepCost = (diagonal ? 1.414 : 1) + (stepY > node.Y ? 1 : 0) + (node.Y - stepY) * 0.5
                               + (world.GetBlock(nx, stepY, nz) == Blocks.Water ? 2 : 0);
                var newCost = cost[node] + stepCost;
                if (cost.TryGetValue(next, out var old) && old <= newCost)
                    continue;
                cost[next] = newCost;
                cameFrom[next] = node;
                open.Enqueue(next, newCost + Heuristic(next, goal));
            }
        }
        if (best == start)
            return null;
        var path = new List<(int X, int Y, int Z)>();
        for (var at = best; at != start; at = cameFrom[at])
            path.Add(at);
        path.Reverse();
        return path;
    }

    // On a chest, a path or farmland, a mob counts as standing in the block above.
    private const double AlmostFull = 0.2;

    private static bool Passable(World world, int x, int y, int z, int height)
    {
        for (var h = 0; h < height; h++)
            if (world.GetBlock(x, y + h, z) is not { } block || BlockPhysics.PathOf(block) is not (BlockPhysics.Path.Free or BlockPhysics.Path.Low) || Dangerous(block))
                return false;
        return true;
    }

    private static bool Standable(World world, int x, int y, int z, int height) =>
        world.GetBlock(x, y - 1, z) is { } floor && Passable(world, x, y, z, height)
        && (BlockPhysics.PathOf(floor) == BlockPhysics.Path.Floor && !Dangerous(floor) || BlockPhysics.PathOf(world.GetBlock(x, y, z)!) == BlockPhysics.Path.Low);

    private static byte[] _dangerous = [];

    // Same cache as BlockPhysics.IsSolid: paths ask it for every block they look at.
    private static bool Dangerous(BlockType block)
    {
        var table = _dangerous;
        if (block.Id >= table.Length)
        {
            var grown = new byte[Math.Max(Blocks.Count, block.Id + 1)];
            Array.Copy(table, grown, table.Length);
            _dangerous = table = grown;
        }
        ref var known = ref table[block.Id];
        if (known == 0)
            known = block.Name is "minecraft:lava" or "minecraft:flowing_lava" or "minecraft:fire" or "minecraft:soul_fire" or "minecraft:cactus"
                or "minecraft:magma" or "minecraft:sweet_berry_bush" or "minecraft:campfire" ? (byte)2 : (byte)1;
        return known == 2;
    }

    private static bool LineOfSight(Mob mob, BedrockConnection player) =>
        LineOfSight(mob, player.Position.X, player.Position.Y, player.Position.Z);

    private static bool LineOfSight(Mob mob, double x, double y, double z)
    {
        var world = mob.World!;
        double sx = mob.X, sy = mob.Y + mob.Height * 0.85, sz = mob.Z;
        double dx = x - sx, dy = y - sy, dz = z - sz;
        var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        var steps = (int)(length / 0.3);
        for (var i = 1; i < steps; i++)
        {
            var t = i / (double)steps;
            if (BlockPhysics.IsSolid(world.GetBlock((int)Math.Floor(sx + dx * t), (int)Math.Floor(sy + dy * t), (int)Math.Floor(sz + dz * t))))
                return false;
        }
        return true;
    }

    private int DropAhead(Mob mob, double stepX, double stepZ)
    {
        int x = (int)Math.Floor(mob.X + stepX * 4), z = (int)Math.Floor(mob.Z + stepZ * 4), y = (int)Math.Floor(mob.Y + AlmostFull);
        var drop = 0;
        while (drop < 5 && !BlockPhysics.IsSolid(mob.World!.GetBlock(x, y - 1 - drop, z)))
            drop++;
        return drop;
    }

    // --- Ranged attacks ---

    // A drowned with a trident throws it from 3 to 10 blocks, every 1 to 3 seconds (bedrock-samples); closer it hits.
    private bool ThrowsTrident(Mob mob, BedrockConnection target, double dist)
    {
        if (!mob.Trident)
            return false;
        var throws = dist is > 3 and < 10 && LineOfSight(mob, target);
        Aim(mob, target, throws);
        if (throws && mob.AttackCooldown == 0)
        {
            mob.AttackCooldown = 20 + _random.Next(41);
            ShootArrow(mob, target);
        }
        return throws;
    }

    // A real arrow with vanilla's aim (a third of the target's height), arc (+20 % of the distance) and spread (less in hard).
    private void ShootArrow(Mob mob, BedrockConnection target)
    {
        var trident = mob.Trident; // faster than an arrow: hardly an arc
        var from = new System.Numerics.Vector3((float)mob.X, (float)(mob.Y + mob.Height * 0.85), (float)mob.Z);
        float dx = target.Position.X - from.X, dz = target.Position.Z - from.Z;
        var dy = target.Position.Y - BedrockConnection.EyeHeight + 0.6f - from.Y; // a third of the height: the arc lifts it to the chest
        var horizontal = MathF.Sqrt(dx * dx + dz * dz);
        var direction = System.Numerics.Vector3.Normalize(new(dx, dy + horizontal * (trident ? 0.03f : 0.2f), dz));
        var spread = 0.0075f * (16 - 4 * (int)server.Config.Difficulty);
        direction += new System.Numerics.Vector3(Gaussian(), Gaussian(), Gaussian()) * spread;
        if (trident)
        {
            server.Projectiles.Shoot(mob, ProjectileManager.Trident, from + direction * 0.5f, direction * 4, Scaled(8));
            server.PlaySound("item.trident.throw", mob.X, mob.Y, mob.Z, mob.World);
            return;
        }
        // Strays shoot arrows of slowness, the bogged arrows of poison (potion ids).
        var potion = mob.Kind == MobKind.Stray ? (short)18 : mob.Kind == MobKind.Bogged ? (short)25 : (short)0;
        server.Projectiles.Shoot(mob, ProjectileManager.Arrow, from + direction * 0.5f, direction * 1.6f, Scaled(2 + _random.Next(3)), potion);
        server.PlaySound("random.bow", mob.X, mob.Y, mob.Z, mob.World);
    }

    // Vanilla Witch.performRangedAttack: slowness from afar, poison while the target is healthy, sometimes weakness up
    // close, else harming; thrown in an arc at 0.75 blocks a tick.
    private void ThrowPotion(Mob mob, BedrockConnection target, double dist)
    {
        short potion = dist >= 8 && target.GetEffect(EffectType.Slowness) is null ? (short)17
            : target.Health >= 8 && target.GetEffect(EffectType.Poison) is null ? (short)25
            : dist <= 3 && target.GetEffect(EffectType.Weakness) is null && _random.Next(4) == 0 ? (short)34
            : (short)23;
        var from = new System.Numerics.Vector3((float)mob.X, (float)(mob.Y + mob.Height - 0.1), (float)mob.Z);
        float dx = target.Position.X - from.X, dz = target.Position.Z - from.Z;
        var dy = target.Position.Y - BedrockConnection.EyeHeight + 1.1f - from.Y;
        var horizontal = MathF.Sqrt(dx * dx + dz * dz);
        var direction = System.Numerics.Vector3.Normalize(new(dx, dy + horizontal * 0.2f, dz));
        server.Projectiles.Shoot(mob, ProjectileManager.SplashPotion, from + direction * 0.5f, direction * 0.75f, 0, potion);
        server.PlaySound("mob.witch.throw", mob.X, mob.Y, mob.Z, mob.World);
    }

    private void ShootFireball(Mob mob, BedrockConnection target, string identifier, float speed, float damage, float spread)
    {
        var from = new System.Numerics.Vector3((float)mob.X, (float)(mob.Y + mob.Height / 2), (float)mob.Z);
        var to = new System.Numerics.Vector3(target.Position.X, target.Position.Y - 0.6f, target.Position.Z);
        var direction = System.Numerics.Vector3.Normalize(to - from)
                        + new System.Numerics.Vector3(Gaussian(), Gaussian(), Gaussian()) * spread;
        direction = System.Numerics.Vector3.Normalize(direction);
        server.Projectiles.Shoot(mob, identifier, from + direction * (mob.Width / 2 + 0.6f), direction * speed, damage);
        server.PlaySound(identifier == ProjectileManager.Fireball ? "mob.ghast.fireball" : "mob.blaze.shoot", mob.X, mob.Y, mob.Z, mob.World);
    }

    private float Gaussian() => (float)(_random.NextDouble() + _random.NextDouble() + _random.NextDouble() - 1.5);

    // --- Flying mobs: bats, phantoms, ghasts, blazes, bees, allays, vexes ---

    private void ThinkFlying(Mob mob, BedrockConnection? player, double distance, double speed, bool day)
    {
        var survival = player is not null && player.GameMode is not (GameMode.Creative or GameMode.Spectator) && !player.Dead;
        if (mob.Kind == MobKind.Bat)
        {
            // Erratic flight in caves.
            if (mob.FlyTarget is null || _random.Next(30) == 0 || Reached(mob, mob.FlyTarget.Value))
                mob.FlyTarget = RandomAir(mob, 6, 3);
            if (mob.FlyTarget is { } bat)
                HeadTo(mob, bat.X, bat.Y, bat.Z, 0.12);
            return;
        }
        if (mob.Kind == MobKind.Phantom)
        {
            ThinkPhantom(mob, survival && distance < 64 && SkyAccess(mob.World!, (int)Math.Floor(player!.Position.X),
                (int)Math.Floor(player.Position.Y), (int)Math.Floor(player.Position.Z)) ? player : null);
            return;
        }
        if (mob.Kind == MobKind.Ghast)
        {
            if (survival && distance < 64 && LineOfSight(mob, player!))
            {
                Look(mob, player!.Position.X, player.Position.Z);
                if (mob.AttackCooldown == 0)
                {
                    mob.AttackCooldown = 60;
                    ShootFireball(mob, player, ProjectileManager.Fireball, 1.6f, 6, 0.02f);
                }
            }
            if (mob.FlyTarget is null || _random.Next(80) == 0 || Reached(mob, mob.FlyTarget.Value))
                mob.FlyTarget = RandomAir(mob, 16, 6);
            if (mob.FlyTarget is { } ghast)
                HeadTo(mob, ghast.X, ghast.Y, ghast.Z, 0.05, look: !(survival && distance < 64));
            return;
        }

        var target = Target(mob, player, distance, day);
        ShowTarget(mob, target);
        if (target is not null)
        {
            var feet = target.Position.Y - BedrockConnection.EyeHeight;
            var dist = Math.Sqrt(Distance2(mob, target));
            if (mob.Kind == MobKind.Blaze)
            {
                // Hovers two blocks above the player's feet and fires three small fireballs every five seconds.
                if (dist > 6)
                    HeadTo(mob, target.Position.X, feet + 2, target.Position.Z, speed);
                else
                {
                    HeadTo(mob, mob.X, feet + 2, mob.Z, speed * 0.5, look: false);
                    Look(mob, target.Position.X, target.Position.Z);
                }
                if (mob.AttackCooldown == 0 && LineOfSight(mob, target))
                {
                    if (mob.Burst == 0)
                        mob.Burst = 3;
                    ShootFireball(mob, target, ProjectileManager.SmallFireball, 1.3f, Scaled(5), 0.08f);
                    mob.AttackCooldown = --mob.Burst > 0 ? 6 : 100;
                }
                return;
            }
            HeadTo(mob, target.Position.X, target.Position.Y - 0.6, target.Position.Z, speed * 1.4);
            if (dist < 1.2 + mob.Width && mob.AttackCooldown == 0)
            {
                mob.AttackCooldown = 20;
                Hit(mob, target, Scaled(mob.Kind.Damage));
            }
            return;
        }
        // Bees, allays, parrots...: hover around, close to the ground.
        if (mob.FlyTarget is null || _random.Next(60) == 0 || Reached(mob, mob.FlyTarget.Value))
            mob.FlyTarget = RandomAir(mob, 8, 2);
        if (mob.FlyTarget is { } around)
            HeadTo(mob, around.X, around.Y, around.Z, speed * 0.6);
    }

    // Phantoms circle high above their target, then swoop down to bite and climb back.
    private void ThinkPhantom(Mob mob, BedrockConnection? target)
    {
        if (target is null)
        {
            mob.SwoopTicks = 0;
            mob.CircleAngle += 0.04;
            HeadTo(mob, mob.X + Math.Cos(mob.CircleAngle) * 4, mob.Y + (_random.NextDouble() - 0.5) * 0.5, mob.Z + Math.Sin(mob.CircleAngle) * 4, 0.15);
            return;
        }
        var (px, py, pz) = target.Position;
        if (mob.SwoopTicks > 0)
        {
            mob.SwoopTicks--;
            HeadTo(mob, px, py - 0.8, pz, 0.35);
            if (Math.Sqrt(Distance2(mob, target)) < 1.6)
            {
                Hit(mob, target, Scaled(mob.Kind.Damage));
                mob.SwoopTicks = 0;
                mob.AttackCooldown = 80 + _random.Next(60);
            }
            return;
        }
        mob.CircleAngle += 0.05;
        HeadTo(mob, px + Math.Cos(mob.CircleAngle) * 12, py + 10, pz + Math.Sin(mob.CircleAngle) * 12, 0.22);
        if (mob.AttackCooldown == 0 && _random.Next(40) == 0)
            mob.SwoopTicks = 60;
    }

    // --- Swimming mobs: fish, squids, dolphins, guardians, drowned ---

    private void ThinkSwimming(Mob mob, BedrockConnection? player, double distance, double speed, bool day)
    {
        var target = Target(mob, player, distance, day);
        ShowTarget(mob, target);
        if (target is not null)
        {
            var dist = Math.Sqrt(Distance2(mob, target));
            if (mob.Kind == MobKind.Guardian || mob.Kind == MobKind.ElderGuardian)
            {
                // Laser beam: hits after the charge when the player stays in sight.
                Look(mob, target.Position.X, target.Position.Z);
                if (dist < 15 && mob.AttackCooldown == 0 && LineOfSight(mob, target))
                {
                    mob.AttackCooldown = 60;
                    Hit(mob, target, Scaled(mob.Kind == MobKind.ElderGuardian ? 8 : 6));
                }
                if (dist > 8)
                    HeadTo(mob, target.Position.X, target.Position.Y - 1, target.Position.Z, speed, water: true);
                return;
            }
            if (ThrowsTrident(mob, target, dist))
            {
                Look(mob, target.Position.X, target.Position.Z);
                mob.Vx = mob.Vy = mob.Vz = 0;
                return;
            }
            HeadTo(mob, target.Position.X, target.Position.Y - 1, target.Position.Z, speed * 1.3, water: !mob.Kind.Amphibious);
            if (dist < 1.2 + mob.Width && mob.AttackCooldown == 0)
            {
                mob.AttackCooldown = 20;
                Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventAttack));
                Hit(mob, target, Scaled(mob.Kind.Damage));
            }
            return;
        }
        if (mob.PanicTicks > 0 && mob.FleeFrom is { } from)
        {
            mob.PanicTicks--;
            HeadTo(mob, mob.X + (mob.X - from.X), mob.Y, mob.Z + (mob.Z - from.Z), speed * 1.6, water: true);
            return;
        }
        if (mob.FlyTarget is null || _random.Next(80) == 0 || Reached(mob, mob.FlyTarget.Value))
            mob.FlyTarget = RandomWater(mob, 7, 3);
        if (mob.FlyTarget is { } swim)
            HeadTo(mob, swim.X, swim.Y, swim.Z, speed * 0.7, water: true);
        else
            mob.Vx = mob.Vy = mob.Vz = 0;
    }

    private static bool InWater(Mob mob) => WaterAt(mob.World!, mob.X, mob.Y + mob.Height / 2, mob.Z);

    private static bool WaterAt(World world, double x, double y, double z) =>
        world.GetBlock((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Floor(z)) is { } b
        && (b == Blocks.Water || b.Name == "minecraft:flowing_water");

    private static bool Reached(Mob mob, (double X, double Y, double Z) at) =>
        Math.Abs(at.X - mob.X) < 0.6 && Math.Abs(at.Y - mob.Y) < 0.6 && Math.Abs(at.Z - mob.Z) < 0.6;

    private (double X, double Y, double Z)? RandomAir(Mob mob, int horizontal, int vertical)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            double x = mob.X + _random.Next(-horizontal, horizontal + 1), y = mob.Y + _random.Next(-vertical, vertical + 2),
                z = mob.Z + _random.Next(-horizontal, horizontal + 1);
            if (!Collides(mob, x, y, z) && !WaterAt(mob.World!, x, y, z) && y > Chunk.MinY + 2)
                return (x, y, z);
        }
        return null;
    }

    private (double X, double Y, double Z)? RandomWater(Mob mob, int horizontal, int vertical)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            double x = mob.X + _random.Next(-horizontal, horizontal + 1), y = mob.Y + _random.Next(-vertical, vertical + 1),
                z = mob.Z + _random.Next(-horizontal, horizontal + 1);
            if (WaterAt(mob.World!, x, y, z) && WaterAt(mob.World!, x, y + mob.Height, z) && !Collides(mob, x, y, z))
                return (x, y, z);
        }
        return null;
    }

    private static void Look(Mob mob, double x, double z) => mob.Yaw = (float)(Math.Atan2(-(x - mob.X), z - mob.Z) * 180 / Math.PI);

    // Flyers and swimmers steer in three dimensions; a swimmer (not amphibious) never leaves the water upwards.
    private static void HeadTo(Mob mob, double x, double y, double z, double speed, bool water = false, bool look = true)
    {
        double dx = x - mob.X, dy = y - mob.Y, dz = z - mob.Z;
        var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (length < 0.05)
        {
            mob.Vx = mob.Vy = mob.Vz = 0;
            return;
        }
        // Turn smoothly instead of snapping.
        mob.Vx = mob.Vx * 0.6 + dx / length * speed * 0.4;
        mob.Vy = mob.Vy * 0.6 + dy / length * speed * 0.4;
        mob.Vz = mob.Vz * 0.6 + dz / length * speed * 0.4;
        if (water && !WaterAt(mob.World!, mob.X + mob.Vx, mob.Y + mob.Height + mob.Vy, mob.Z + mob.Vz))
            mob.Vy = Math.Min(mob.Vy, 0);
        if (look && Math.Abs(dx) + Math.Abs(dz) > 0.05)
            Look(mob, x, z);
    }

    // No gravity: flyers and swimmers in water keep their speed (with drag) and stop against blocks.
    private void FreePhysics(Mob mob)
    {
        if (!Collides(mob, mob.X + mob.Vx, mob.Y, mob.Z))
            mob.X += mob.Vx;
        else
            (mob.Vx, mob.FlyTarget) = (0, null);
        if (!Collides(mob, mob.X, mob.Y + mob.Vy, mob.Z))
            mob.Y += mob.Vy;
        else
            (mob.Vy, mob.FlyTarget) = (0, null);
        if (!Collides(mob, mob.X, mob.Y, mob.Z + mob.Vz))
            mob.Z += mob.Vz;
        else
            (mob.Vz, mob.FlyTarget) = (0, null);
        mob.Vx *= 0.91;
        mob.Vy *= 0.91;
        mob.Vz *= 0.91;
        mob.FallDistance = 0;
        mob.OnGround = Collides(mob, mob.X, mob.Y - 0.05, mob.Z);
        if (mob.Y < Chunk.MinY - 32)
            Damage(mob, 1000, null, source: DamageSource.Void());
    }

    // --- Spawning of water, flying and Nether mobs ---

    private void TrySpawnPhantoms(World world, BedrockConnection player)
    {
        var (px, py, pz) = player.Position;
        if (player.GameMode is GameMode.Creative or GameMode.Spectator || !SkyAccess(world, (int)Math.Floor(px), (int)Math.Floor(py), (int)Math.Floor(pz)))
            return;
        var height = py + 20 + _random.Next(15);
        for (var i = 0; i < 1 + _random.Next(3); i++)
            Spawn(MobKind.Phantom, px + _random.Next(-4, 5), Math.Min(height, Chunk.MaxY - 2), pz + _random.Next(-4, 5), world);
    }

    // --- Breeding and interactions ---

    private static string? BucketFor(MobKind kind) =>
        kind == MobKind.Cod ? "cod_bucket" : kind == MobKind.Salmon ? "salmon_bucket" : kind == MobKind.TropicalFish ? "tropical_fish_bucket"
        : kind == MobKind.Pufferfish ? "pufferfish_bucket" : kind == MobKind.Axolotl ? "axolotl_bucket" : kind == MobKind.Tadpole ? "tadpole_bucket" : null;

    private static bool Eats(MobKind kind, ItemStack? item) =>
        item is not null && Food.TryGetValue(kind.Id, out var food) && food.Contains(item.Type.Name["minecraft:".Length..]);

    private Mob? FindPartner(Mob mob)
    {
        Mob? best = null;
        var bestDist = 8.0 * 8;
        foreach (var other in _mobs)
        {
            if (other == mob || other.Kind != mob.Kind || other.World != mob.World || other.LoveTicks <= 0 || other.Baby || other.Dead)
                continue;
            var d = Distance2(other, mob.X, mob.Z);
            if (d < bestDist)
                (best, bestDist) = (other, d);
        }
        return best;
    }

    private void Breed(Mob a, Mob b)
    {
        foreach (var parent in new[] { a, b })
        {
            parent.LoveTicks = 0;
            parent.AgeTicks = BreedCooldownTicks;
            Broadcast(parent, parent.DataPacket());
        }
        var baby = Spawn(a.Kind, (a.X + b.X) / 2, Math.Max(a.Y, b.Y), (a.Z + b.Z) / 2, a.World);
        if (baby is null)
            return;
        baby.Baby = true;
        baby.AgeTicks = -AdultAgeTicks;
        baby.Persistent = true;
        if (a.Kind == MobKind.Sheep)
            baby.Colour = _random.Next(2) == 0 ? a.Colour : b.Colour;
        server.DropExperience(1 + _random.Next(7), baby.X, baby.Y, baby.Z, baby.World);
        a.LoveCause = b.LoveCause = null;
    }

    /// <summary>
    /// A player right-clicks a mob: food (breeding, babies grow faster), shears on a sheep, a bucket on a cow, a bowl on a
    /// mooshroom. Returns false when nothing happens.
    /// </summary>
    public bool Interact(BedrockConnection player, Mob mob)
    {
        if (mob.Dead || mob.World != player.World || Distance2(mob, player) > 8 * 8)
            return false;
        var held = player.HeldItem;
        var name = held?.Type.Name;
        var creative = player.GameMode == GameMode.Creative;

        // Leads: put one on, or take it off when it is the player who holds it.
        if (mob.LeashHolder == player)
        {
            Unleash(mob, drop: !creative);
            return true;
        }
        if (name == "minecraft:lead" && mob.LeashHolder is null && Leashable(mob))
        {
            mob.LeashHolder = player;
            mob.Persistent = true;
            Broadcast(mob, mob.DataPacket());
            server.PlaySound("leashknot.place", mob.X, mob.Y, mob.Z, mob.World);
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        if (PauseGrowth(player, mob, name, creative)) // before feeding
            return true;
        if (InteractGear(player, mob, name, creative)) // before a tamed wolf sits down
            return true;
        if (InteractPet(player, mob, name, creative) is { } done)
            return done;
        if (InteractGolem(player, mob, name, creative) || InteractTrader(player, mob, name, creative)
            || InteractSulfurCube(player, mob, name, creative))
            return true;
        // Saddles, then riding.
        if (name == "minecraft:saddle" && Saddleable(mob.Kind) && !mob.Saddled && !mob.Baby)
        {
            mob.Saddled = true;
            mob.Persistent = true;
            Broadcast(mob, mob.DataPacket());
            server.PlaySound("mob.horse.leather", mob.X, mob.Y, mob.Z, mob.World);
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        if ((mob.Saddled || mob.Tamed && TamedByRiding(mob.Kind)) && mob.Rider is null && !mob.Baby && !Eats(mob.Kind, held) && name != "minecraft:name_tag")
            return server.Vehicles.Mount(player, mob);
        // A name tag renamed on an anvil names the mob, which then stays in the world.
        if (name == "minecraft:name_tag" && held!.CustomName is { Length: > 0 } tag)
        {
            mob.NameTag = tag;
            mob.Persistent = true;
            Broadcast(mob, mob.DataPacket());
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            return true;
        }
        // A water bucket scoops up a fish (or an axolotl, a tadpole).
        if (name == "minecraft:water_bucket" && BucketFor(mob.Kind) is { } bucketName && ItemStack.Of(bucketName) is { } bucket)
        {
            Remove(mob, EntityDespawnReason.Removed);
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            player.GiveItem(bucket);
            return true;
        }
        // An empty one takes a medium sulfur cube without a block.
        if (name == "minecraft:bucket" && mob.Kind == MobKind.SulfurCube && !mob.Baby && mob.Carried is null && ItemStack.Of("sulfur_cube_bucket") is { } cube)
        {
            Remove(mob, EntityDespawnReason.Removed);
            server.PlaySound("item.sulfur_cube.fill", mob.X, mob.Y, mob.Z, mob.World);
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            player.GiveItem(cube);
            return true;
        }
        if (DropRules.IsTool(name, "shears") && mob.Kind == MobKind.Sheep && !mob.Sheared && !mob.Baby)
        {
            if (server.Events.HasSheepShear)
            {
                var shearEv = new SheepShearEvent(player, mob);
                if (!server.Events.OnSheepShear(shearEv)) return true;
            }
            player.WearHeld(1);
            ShearSheep(mob);
            return true;
        }
        var milk = name == "minecraft:bucket" && (mob.Kind == MobKind.Cow || mob.Kind == MobKind.Mooshroom) ? "milk_bucket"
            : name == "minecraft:bowl" && mob.Kind == MobKind.Mooshroom ? "mushroom_stew" : null;
        if (milk is not null && !mob.Baby)
        {
            if (!creative)
                player.Send(player.Inventory.ConsumeHeld());
            if (ItemStack.Of(milk) is { } filled)
                player.GiveItem(filled);
            return true;
        }
        if (!Eats(mob.Kind, held) || TameItems.ContainsKey(mob.Kind.Id) && !mob.Tamed)
            return false;
        if (mob.Baby && mob.State.GrowthPaused)
            return false; // food does not make it grow either
        mob.Persistent = true; // fed: it stays in the world
        if (mob.Baby)
            mob.AgeTicks = Math.Min(0, mob.AgeTicks + AdultAgeTicks / 10);
        else if (mob.AgeTicks > 0 || mob.LoveTicks > 0)
            return false; // cooling down after breeding, or already in love
        else
        {
            mob.LoveTicks = LoveTicks;
            mob.LoveCause = player;
            Broadcast(mob, mob.DataPacket());
            Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventLoveParticles));
        }
        if (!creative)
            player.Send(player.Inventory.ConsumeHeld());
        return true;
    }

    // --- Physics ---

    private void Physics(Mob mob, long tick)
    {
        var world = mob.World!;
        var feet = world.GetBlock((int)Math.Floor(mob.X), (int)Math.Floor(mob.Y), (int)Math.Floor(mob.Z));
        var inWater = feet == Blocks.Water || feet?.Name == "minecraft:flowing_water";
        Environment(mob, feet, inWater, tick);
        if (mob.Dead || Soak(mob, inWater, tick) || Frost(mob))
            return;
        if (BallOf(mob) is { } ball)
        {
            Roll(mob, ball);
            return;
        }
        if (mob.Kind.Movement == MobMovement.Fly || mob.Kind.Movement == MobMovement.Swim && InWater(mob))
        {
            mob.DryTicks = 0;
            FreePhysics(mob);
            return;
        }
        // Fish, squids and dolphins out of water: they flop and suffocate.
        if (mob.Kind.Movement == MobMovement.Swim && !mob.Kind.Amphibious)
        {
            if (++mob.DryTicks > 60 && mob.DryTicks % 20 == 0)
                Damage(mob, 1, null, source: DamageSource.Drowning());
            if (mob.OnGround && _random.Next(10) == 0)
                (mob.Vx, mob.Vy, mob.Vz) = ((_random.NextDouble() - 0.5) * 0.2, 0.3, (_random.NextDouble() - 0.5) * 0.2);
            if (mob.Dead)
                return;
        }
        if (inWater)
            mob.Vy = Math.Min(mob.Vy + 0.06, 0.12);
        else
            mob.Vy = (mob.Vy - 0.08) * 0.98;

        // Walks up a slab or a carpet, jumps on a block (a fence is too high).
        if (mob.OnGround && (mob.Vx != 0 || mob.Vz != 0) && Collides(mob, mob.X + mob.Vx, mob.Y, mob.Z + mob.Vz))
        {
            if (BlockPhysics.StepUp(world, mob.X, mob.Y, mob.Z, mob.Vx, mob.Vz, mob.Width / 2 - 0.01, mob.Height - 0.01) is { } step)
                mob.Y = step;
            else if (!Collides(mob, mob.X + mob.Vx, mob.Y + 1.1, mob.Z + mob.Vz))
                mob.Vy = 0.42;
            else
                Climb(mob);
        }
        else
            Climb(mob);

        var ny = mob.Y + mob.Vy;
        if (Collides(mob, mob.X, ny, mob.Z))
        {
            if (mob.Vy < 0)
            {
                mob.OnGround = true;
                mob.Y = BlockPhysics.Land(world, mob.X, ny, mob.Z, mob.Y, mob.Width / 2 - 0.01, mob.Height - 0.01);
                Land(mob, inWater);
            }
            mob.Vy = 0;
        }
        else
        {
            if (mob.Vy < 0 && !inWater)
                mob.FallDistance -= mob.Vy;
            else if (inWater)
                mob.FallDistance = 0;
            mob.Y = ny;
            mob.OnGround = false;
        }
        if (!Collides(mob, mob.X + mob.Vx, mob.Y, mob.Z))
            mob.X += mob.Vx;
        if (!Collides(mob, mob.X, mob.Y, mob.Z + mob.Vz))
            mob.Z += mob.Vz;
        var friction = mob.OnGround ? 0.6 : 0.91;
        mob.Vx *= friction;
        mob.Vz *= friction;
        if (mob.Y < Chunk.MinY - 32)
            Damage(mob, 1000, null, source: DamageSource.Void());
    }

    // Vanilla fall damage: 1 per block beyond 3 (chickens flutter down).
    private void Land(Mob mob, bool inWater)
    {
        var fallen = mob.FallDistance;
        mob.FallDistance = 0;
        if (fallen > 3 && !inWater && mob.Kind != MobKind.Chicken && mob.Kind != MobKind.Breeze && !IsGolem(mob.Kind))
            Damage(mob, (float)Math.Floor(fallen - 3), null, source: DamageSource.Fall((float)fallen));
    }

    // Lava, fire, water and daylight.
    private void Environment(Mob mob, BlockType? feet, bool inWater, long tick)
    {
        var name = feet?.Name;
        if (name is "minecraft:lava" or "minecraft:flowing_lava")
        {
            mob.FireTicks = Math.Max(mob.FireTicks, 300);
            if (tick % 10 == 0)
                Damage(mob, 4, null, source: DamageSource.Lava());
        }
        else if (name is "minecraft:fire" or "minecraft:soul_fire")
            mob.FireTicks = Math.Max(mob.FireTicks, 160);
        var wet = inWater || name == "minecraft:powder_snow"; // both put fire out
        if (wet)
            mob.FireTicks = 0;
        if (mob.Dead)
            return;

        var world = mob.World!;
        var sunburn = mob.Burning && mob.FireTicks <= 0 && mob.Kind.BurnsInDaylight; // keeps burning until the sun check below
        if (tick % 20 == 0 && mob.Kind.BurnsInDaylight)
            sunburn = !wet && world.Dimension == 0 && world.Time % 24000 is < 12500 or > 23500 && SkyAbove(mob);
        if (mob.FireTicks > 0)
            mob.FireTicks--;
        var burning = !mob.Kind.FireImmune && (mob.FireTicks > 0 || sunburn);
        if (burning != mob.Burning)
        {
            mob.Burning = burning;
            Broadcast(mob, mob.DataPacket());
        }
        if (burning && tick % 20 == 0)
            Damage(mob, 1, null, source: DamageSource.Fire());
    }

    private bool SkyAbove(Mob mob)
    {
        int x = (int)Math.Floor(mob.X), z = (int)Math.Floor(mob.Z);
        for (var y = (int)Math.Floor(mob.Y + mob.Height); y < Math.Min(Chunk.MaxY, (int)mob.Y + 64); y++)
            if (mob.World!.GetBlock(x, y, z) is { IsAir: false } block && block != Blocks.Water)
                return false; // any cover, leaves included, shades the mob
        return true;
    }

    private bool Collides(Mob mob, double x, double y, double z)
    {
        if (mob.Kind == MobKind.EnderDragon || mob.Kind == MobKind.Vex)
            return false; // they fly through blocks
        var half = mob.Width / 2 - 0.01;
        return BlockPhysics.Blocked(mob.World!, x, y, z, half, mob.Height - 0.01);
    }

    // --- Combat ---

    /// <summary>Takes the wool of a sheep (shears, by hand or from a dispenser); false when it has none to give.</summary>
    internal bool ShearSheep(Mob mob)
    {
        if (mob.Kind != MobKind.Sheep || mob.Sheared || mob.Baby)
            return false;
        mob.Sheared = true;
        Broadcast(mob, mob.DataPacket());
        if (ItemStack.Of(WoolColour(mob.Colour ?? 0), 1 + _random.Next(3)) is { } wool)
            server.DropItem(wool, (float)mob.X, (float)mob.Y + 1, (float)mob.Z, world: mob.World);
        return true;
    }

    /// <summary>Applies damage (with knockback away from the attacker); returns false if the mob is invulnerable now.</summary>
    public bool Damage(Mob mob, float amount, (double X, double Z)? from, BedrockConnection? killer = null, int knockback = 0, int looting = 0, DamageSource? source = null)
    {
        if (mob.Dead || mob.HurtTicks > 0 && from is not null)
            return false;

        if (mob.Kind.FireImmune && source?.Cause is DamageCause.Fire or DamageCause.Lava || BossImmune(mob, source))
            return false;
        if (Dodges(mob, source))
            return false;
        source ??= killer is not null ? DamageSource.PlayerAttack(killer) : DamageSource.Custom();
        if (mob.Kind == MobKind.Creaking && source.Cause != DamageCause.Void && HeartOf(mob) is not null)
            return false;
        if (amount > 0 && (amount = AfterEffects(mob, amount, source)) <= 0)
            return false;
        var pushOnly = amount == 0 && from is not null; // a snowball: no damage, only the knockback
        var ev = new EntityDamageEvent(mob, source, amount, from, killer);
        if (!server.Events.OnEntityDamage(ev))
            return false;

        amount = ev.Damage;
        if (amount < 0 || amount == 0 && !pushOnly)
            return false;
        if (HitBall(mob, source, from, knockback))
            return true;
        amount = ThroughArmour(mob, amount, source);

        mob.Health -= amount;
        mob.HurtTicks = 10;
        mob.CalmTicks = 0;
        Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventHurt));
        if (from is { } fromPos)
        {
            var dx = mob.X - fromPos.X;
            var dz = mob.Z - fromPos.Z;
            var length = Math.Max(0.01, Math.Sqrt(dx * dx + dz * dz));
            mob.Vx = dx / length * (0.4 + 0.5 * knockback);
            mob.Vz = dz / length * (0.4 + 0.5 * knockback);
            mob.Vy = 0.36;
            if (!mob.Kind.Hostile && !mob.Kind.Neutral)
            {
                mob.PanicTicks = 100;
                mob.FleeFrom = fromPos;
            }
        }
        if (mob.Sitting)
        {
            mob.Sitting = false;
            Broadcast(mob, mob.DataPacket());
        }
        if (killer is not null && mob.Kind.Neutral && !(mob.Tamed && mob.Owner == OwnerKey(killer)) && killer.GameMode is not (GameMode.Creative or GameMode.Spectator))
            Anger(mob, killer);
        if (mob.EffectLevel(EffectType.Infested) > 0)
            Infest(mob.World!, mob.X, mob.Y, mob.Z);
        Provoke(mob, source);
        BossHurt(mob, amount, killer, source);
        if (mob.Dead)
            Die(mob, killer, looting);
        return true;
    }

    // A neutral mob attacks the player who hit it; zombie pigmen, wolves and bees call the others around.
    private void Anger(Mob mob, BedrockConnection player)
    {
        var group = mob.Kind == MobKind.ZombiePigman ? 32 : mob.Kind == MobKind.Wolf || mob.Kind == MobKind.Bee ? 16 : 0;
        foreach (var other in group > 0 ? _mobs.Where(m => m.Kind == mob.Kind && m.World == mob.World && Distance2(m, mob.X, mob.Z) < group * group) : [mob])
        {
            var wasAngry = other.AngerTicks > 0;
            other.AngryAt = player;
            other.AngerTicks = AngerTicks;
            if (!wasAngry)
                Broadcast(other, other.DataPacket());
        }
    }

    private void Die(Mob mob, BedrockConnection? killer, int looting)
    {
        // Loot on any death (babies drop nothing); cooked when the mob was burning. Experience only for a player kill.
        var drops = new List<ItemStack>();
        if (mob.Rider is { } rider)
            server.Vehicles.Dismount(rider);
        if (mob.LeashHolder is not null)
            Unleash(mob, drop: true);
        if (mob.Saddled && ItemStack.Of("saddle") is { } saddle)
            drops.Add(saddle);
        if (mob.Carried is { } carried)
            drops.Add(carried);
        if (mob.Body is { } body)
            drops.Add(body);
        if (!mob.Baby)
        {
            foreach (var (item, min, max) in mob.Kind.Loot)
            {
                if (item == "white_wool" && mob.Sheared || !DropsLoot(mob))
                    continue;
                var count = _random.Next(min, max + 1 + (killer is null ? 0 : looting));
                var name = item == "white_wool" && mob.Colour is { } c ? WoolColour(c)
                    : mob.Burning && Cooked.TryGetValue(item, out var cooked) ? cooked : item;
                if (count > 0 && ItemStack.Of(name, count) is { } stack)
                    drops.Add(stack);
            }
        }
        if (killer is not null && !mob.Baby)
            foreach (var (item, chance, bonus) in mob.Kind.RareLoot)
                if (_random.NextDouble() < chance + bonus * looting && ItemStack.Of(item) is { } rare)
                    drops.Add(rare);
        var droppedXp = killer is null || mob.Baby ? 0 : _random.Next(mob.Kind.Experience.Min, mob.Kind.Experience.Max + 1);
        if (killer is not null && (mob.Kind == MobKind.Slime || mob.Kind == MobKind.MagmaCube))
            droppedXp = mob.Variant ?? 4;
        var dropItems = true;

        if (server.Events.HasEntityKilled)
        {
            var killerId = killer is not null ? (ulong)killer.EntityId : 0UL;
            var killedEv = new EntityKilledEvent((ulong)mob.EntityId, mob.Kind.Id, killerId, drops, droppedXp, dropItems);
            if (!server.Events.OnEntityKilled(killedEv))
            {
                mob.Health = 1; // survives with 1 HP
                return;
            }
            droppedXp = killedEv.Experience;
            dropItems = killedEv.DropItems;
        }

        Split(mob);
        if (mob.Effects is not null)
            DeathEffects(mob.World!, new((float)mob.X, (float)mob.Y, (float)mob.Z), mob.EffectLevel(EffectType.WindCharged) > 0, mob.EffectLevel(EffectType.Oozing) > 0, mob);
        Broadcast(mob, EntityPackets.Event(mob.EntityId, EntityPackets.EventDeath));
        if (server.Events.HasEntityDeath)
        {
            var deathEv = new EntityDeathEvent(mob, killer, drops, droppedXp);
            server.Events.OnEntityDeath(deathEv);
            droppedXp = deathEv.DroppedXp;
        }
        if (!server.FeedCatalyst(mob.World!, mob.X, mob.Y, mob.Z, droppedXp) && killer is not null)
            server.DropExperience(droppedXp, mob.X, mob.Y, mob.Z, mob.World);
        if (dropItems)
        {
            foreach (var stack in drops)
                server.DropItem(stack, (float)mob.X, (float)mob.Y + 0.5f, (float)mob.Z, world: mob.World);
        }
        if (mob.Kind == MobKind.EnderDragon)
            server.Events.OnDragonDeath(new DragonDeathEvent((ulong)mob.EntityId, new((float)mob.X, (float)mob.Y, (float)mob.Z), droppedXp));
    }

    private static string WoolColour(int colour) => colour switch
    {
        15 => "black_wool", 7 => "gray_wool", 8 => "light_gray_wool", 12 => "brown_wool", 6 => "pink_wool", _ => "white_wool",
    };

    private void Explode(Mob creeper)
    {
        Remove(creeper, EntityDespawnReason.Death);
        server.Explode(creeper.X, creeper.Y + 0.5, creeper.Z, 3, creeper.World);
    }

    // Vanilla difficulty scaling of mob damage to players.
    private float Scaled(float damage) => server.Config.Difficulty switch
    {
        Difficulty.Peaceful => 0,
        Difficulty.Easy => Math.Min(damage, damage / 2 + 1),
        Difficulty.Hard => damage * 1.5f,
        _ => damage,
    };

    // --- Saving: animals stay in the world ---

    /// <summary>Reads the mobs saved with <paramref name="world"/>; they appear when their chunk is loaded.</summary>
    public void Load(World world)
    {
        var path = Path.Combine(world.Folder, "entities.json");
        world.FinishWrites();
        if (!File.Exists(path))
            return;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<List<SavedMob>>(File.ReadAllBytes(path)) ?? [];
            Dormant(world).AddRange(saved.Where(s => ByFullId.ContainsKey(s.Kind)));
            server.Logger.Debug($"{saved.Count} mob(s) saved in {path}.");
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException)
        {
            server.Logger.Warn($"Could not read {path} ({e.Message}): its mobs are lost.");
        }
    }

    /// <summary>Writes the persistent mobs of <paramref name="world"/> (in loaded chunks or not) to entities.json, in the background.</summary>
    public void Save(World world)
    {
        var mobs = _mobs.Where(m => m.World == world && m.Persistent && !m.Dead).Select(Snapshot).Concat(Dormant(world)).ToList();
        world.WriteLater(Path.Combine(world.Folder, "entities.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(mobs), replaceOnly: mobs.Count == 0);
    }

    private List<SavedMob> Dormant(World world) =>
        _dormant.TryGetValue(world, out var list) ? list : _dormant[world] = [];

    private static SavedMob Snapshot(Mob m) => new(m.Kind.Id, m.X, m.Y, m.Z, m.Yaw, m.Health, m.Colour, m.Baby, m.AgeTicks, m.Sheared, m.NameTag,
        m.Variant, m.MarkVariant, m.Colour2, m.MaxHealth, m.Saddled, m.Tamed, m.Owner, m.Sitting, m.Temper, m.Trident,
        m.State, Mob.SaveStack(m.Carried), Mob.SaveStack(m.Body));

    // Out of the simulation: persistent mobs wait on the side (and in entities.json), the others are gone.
    private void Sleep(Mob mob)
    {
        if (mob.Persistent && !mob.Dead && mob.World is { } world)
            Dormant(world).Add(Snapshot(mob));
        Remove(mob, EntityDespawnReason.ChunkUnload);
    }

    // Mobs waiting for their chunk come back once it is loaded.
    private void Wake(World world)
    {
        if (!_dormant.TryGetValue(world, out var list) || list.Count == 0)
            return;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var s = list[i];
            if (world.LoadedChunk((int)Math.Floor(s.X) >> 4, (int)Math.Floor(s.Z) >> 4) is null)
                continue;
            list.RemoveAt(i);
            _mobs.Add(new Mob(server.NextEntityId(), ByFullId[s.Kind], s.X, s.Y, s.Z)
            {
                World = world, Yaw = s.Yaw, Health = s.Health, Colour = s.Colour, Baby = s.Baby, AgeTicks = s.Age, Sheared = s.Sheared, NameTag = s.NameTag,
                Persistent = true, EggTicks = 6000 + _random.Next(6000),
                Saddled = s.Saddled, Tamed = s.Tamed, Owner = s.Owner, Sitting = s.Sitting, Temper = s.Temper, Trident = s.Trident,
                State = s.State ?? new(), Carried = Mob.LoadStack(s.Carried), Body = Mob.LoadStack(s.Body),
                Variant = s.Variant ?? ByFullId[s.Kind].Variant, MarkVariant = s.Mark, Colour2 = s.Colour2, MaxHealth = s.MaxHealth > 0 ? s.MaxHealth : ByFullId[s.Kind].MaxHealth,
            });
        }
    }

    // What a mob holds in its hand (vanilla spawn equipment).
    private static ItemStack? WeaponOf(MobKind kind) =>
        kind == MobKind.Skeleton || kind == MobKind.Stray || kind == MobKind.Bogged || kind == MobKind.Parched ? Bow.Value
        : kind == MobKind.Pillager ? Crossbow.Value
        : kind == MobKind.WitherSkeleton ? StoneSword.Value
        : kind == MobKind.ZombiePigman || kind == MobKind.Piglin ? GoldenSword.Value
        : kind == MobKind.PiglinBrute ? GoldenAxe.Value
        : kind == MobKind.Vindicator ? IronAxe.Value
        : kind == MobKind.Vex ? IronSword.Value
        : null;

    private static readonly Lazy<ItemStack?> Bow = new(() => ItemStack.Of("bow")), Trident = new(() => ItemStack.Of("trident")), Crossbow = new(() => ItemStack.Of("crossbow")),
        StoneSword = new(() => ItemStack.Of("stone_sword")), GoldenSword = new(() => ItemStack.Of("golden_sword")), GoldenAxe = new(() => ItemStack.Of("golden_axe")),
        IronAxe = new(() => ItemStack.Of("iron_axe")), IronSword = new(() => ItemStack.Of("iron_sword"));

    // --- Visibility ---

    private void Sync(Mob mob, List<BedrockConnection> players)
    {
        foreach (var player in players)
        {
            var visible = player.World == mob.World && Distance2(mob, player) < ViewDistance * ViewDistance;
            if (visible && mob.Viewers.Add(player))
            {
                player.Send(mob.AddPacket());
                ShowBoss(mob, player);
                if (mob.ColdTicks > 0)
                    player.Send(ColdPacket(mob));
                if ((mob.Carried ?? (mob.Trident ? Trident.Value : ThrowsIce(mob) ? IceBall.Value : WeaponOf(mob.Kind))) is { } weapon) // what it holds: the bow is what the skeleton draws
                    player.Send(Network.InventoryPackets.MobEquipment(mob.EntityId, weapon, 0, 0));
                if (mob.Body is not null)
                    player.Send(mob.BodyPacket());
                if (mob.ShownTarget != 0)
                    player.Send(EntityPackets.SetTarget(mob.EntityId, mob.ShownTarget));
                if (mob.Rider is { } rider)
                    player.Send(VehicleManager.Link(mob.EntityId, rider.EntityId, mount: true));
            }
            else if (!visible && mob.Viewers.Remove(player))
                player.Send(Bedrokia.Protocol.Packets.RemoveActor(mob.EntityId));
        }
        mob.Viewers.RemoveWhere(v => !v.IsInGame || v.World != mob.World);
        var (lx, ly, lz, lyaw) = mob.LastSent;
        if (Math.Abs(mob.X - lx) + Math.Abs(mob.Y - ly) + Math.Abs(mob.Z - lz) < 0.001 && Math.Abs(mob.Yaw - lyaw) < 0.5 && Math.Abs(mob.Pitch - mob.LastPitch) < 2)
            return;
        mob.LastSent = (mob.X, mob.Y, mob.Z, mob.Yaw);
        mob.LastPitch = mob.Pitch;
        Broadcast(mob, EntityPackets.MoveAbsolute(mob.EntityId, mob.X, mob.Y, mob.Z, mob.Pitch, mob.Yaw, mob.OnGround));
    }

    private void Broadcast(Mob mob, byte[] packet)
    {
        foreach (var viewer in mob.Viewers)
            viewer.Send(packet);
    }

    /// <summary>Removes a mob from the world at once (a plugin's event mob that ran away...), without drops.</summary>
    public void Remove(Mob mob, EntityDespawnReason reason = EntityDespawnReason.Death)
    {
        server.Events.OnEntityDespawn(new EntityDespawnEvent(mob, reason));
        _mobs.Remove(mob);
        if (HasBossBar(mob))
            Broadcast(mob, Bedrokia.Protocol.Packets.BossEventHide(mob.EntityId));
        Broadcast(mob, Bedrokia.Protocol.Packets.RemoveActor(mob.EntityId));
        mob.Viewers.Clear();
    }

    /// <summary>A world closes: its mobs go, already saved.</summary>
    internal void Forget(World world)
    {
        foreach (var mob in _mobs.Where(m => m.World == world).ToList())
            Remove(mob, EntityDespawnReason.ChunkUnload);
        foreach (var knot in _knots.Where(k => k.World == world).ToList())
            RemoveKnot(knot);
        _hazards.RemoveAll(h => h.World == world);
        _dormant.Remove(world);
    }

    /// <summary>A player left: forget it as a viewer.</summary>
    public void Forget(BedrockConnection player)
    {
        foreach (var mob in _mobs)
        {
            mob.Viewers.Remove(player);
            if (mob.AngryAt == player)
                mob.AngryAt = null;
            if (mob.LoveCause == player)
                mob.LoveCause = null;
            if (mob.LeashHolder == player)
                Unleash(mob, drop: true);
            if (mob.Rider == player)
                mob.Rider = null;
        }
        foreach (var knot in _knots)
            knot.Viewers.Remove(player);
    }

    // --- Riding and leads ---

    /// <summary>Mobs a saddle goes on.</summary>
    public static bool Saddleable(MobKind kind) => kind == MobKind.Pig || kind == MobKind.Strider || kind == MobKind.Nautilus || kind == MobKind.ZombieNautilus || ClientSteered(kind);

    /// <summary>Mounts steered by the rider's client (the others go where their rider looks, holding their bait on a stick).</summary>
    public static bool ClientSteered(MobKind kind) =>
        kind == MobKind.Horse || kind == MobKind.Donkey || kind == MobKind.Mule || kind == MobKind.Camel
        || kind == MobKind.SkeletonHorse || kind == MobKind.ZombieHorse || kind == MobKind.CamelHusk;

    /// <summary>Height of the rider's eyes above the mob's feet.</summary>
    public static float SeatHeight(MobKind kind) =>
        kind == MobKind.Pig ? 1.85f : kind == MobKind.Strider ? 2.6f : kind == MobKind.Camel || kind == MobKind.CamelHusk ? 3.2f
        : kind == MobKind.HappyGhast ? 5.02f : kind == MobKind.Nautilus || kind == MobKind.ZombieNautilus ? 2.145f : 2.4f;

    private static bool Leashable(Mob mob) => !mob.Kind.Hostile && mob.Kind.Movement != MobMovement.Swim && mob.Kind != MobKind.Bat;

    // Feet position of what holds the lead; null when it is gone.
    private static (double X, double Y, double Z)? HolderPosition(Mob mob) => mob.LeashHolder switch
    {
        BedrockConnection { IsInGame: true, Dead: false } player when player.World == mob.World =>
            (player.Position.X, player.Position.Y - BedrockConnection.EyeHeight, player.Position.Z),
        LeashKnot knot when knot.World == mob.World && knot.World.GetBlock(knot.X, knot.Y, knot.Z)?.Name.EndsWith("_fence") == true =>
            (knot.X + 0.5, knot.Y, knot.Z + 0.5),
        _ => null,
    };

    private readonly List<LeashKnot> _knots = [];

    public IReadOnlyList<LeashKnot> Knots => _knots;

    public LeashKnot? FindKnot(long entityId) => _knots.FirstOrDefault(k => k.EntityId == entityId);

    /// <summary>The mob is free; with <paramref name="drop"/> its lead falls on the ground.</summary>
    public void Unleash(Mob mob, bool drop)
    {
        if (mob.LeashHolder is null)
            return;
        mob.LeashHolder = null;
        Broadcast(mob, mob.DataPacket());
        if (drop && ItemStack.Of("lead") is { } lead)
            server.DropItem(lead, (float)mob.X, (float)mob.Y + 0.5f, (float)mob.Z, world: mob.World);
    }

    /// <summary>The player clicks a fence: the mobs they lead are tied to it. False when they lead none.</summary>
    public bool TieToFence(BedrockConnection player, int x, int y, int z)
    {
        var led = _mobs.Where(m => m.LeashHolder == player).ToList();
        if (led.Count == 0)
            return false;
        var knot = _knots.FirstOrDefault(k => k.World == player.World && k.X == x && k.Y == y && k.Z == z);
        if (knot is null)
        {
            knot = new LeashKnot(server.NextEntityId(), player.World, x, y, z);
            _knots.Add(knot);
        }
        foreach (var mob in led)
        {
            mob.LeashHolder = knot;
            Broadcast(mob, mob.DataPacket());
        }
        server.PlaySound("leashknot.place", x + 0.5, y + 0.5, z + 0.5, player.World);
        return true;
    }

    /// <summary>A knot is hit: its mobs are free and their leads drop.</summary>
    public void BreakKnot(LeashKnot knot)
    {
        foreach (var mob in _mobs.Where(m => m.LeashHolder == knot).ToList())
            Unleash(mob, drop: true);
        RemoveKnot(knot);
    }

    private void RemoveKnot(LeashKnot knot)
    {
        _knots.Remove(knot);
        foreach (var viewer in knot.Viewers)
            viewer.Send(Bedrokia.Protocol.Packets.RemoveActor(knot.EntityId));
        knot.Viewers.Clear();
        server.PlaySound("leashknot.break", knot.X + 0.5, knot.Y + 0.5, knot.Z + 0.5, knot.World);
    }

    // Knots without mobs or without their fence go away; the others are shown to the players around.
    private void TickKnots(long tick)
    {
        if (tick % 20 == 0)
            foreach (var knot in _knots.ToList())
                if (knot.World.GetBlock(knot.X, knot.Y, knot.Z)?.Name.EndsWith("_fence") != true || _mobs.All(m => m.LeashHolder != knot))
                    BreakKnot(knot);
        if (tick % 2 != 0)
            return;
        foreach (var knot in _knots)
            foreach (var player in _playerScratch)
            {
                var visible = player.World == knot.World && Math.Abs(player.Position.X - knot.X) < ViewDistance && Math.Abs(player.Position.Z - knot.Z) < ViewDistance;
                if (visible && knot.Viewers.Add(player))
                    player.Send(knot.AddPacket());
                else if (!visible && knot.Viewers.Remove(player))
                    player.Send(Bedrokia.Protocol.Packets.RemoveActor(knot.EntityId));
            }
    }

    /// <summary>The rider of a client-steered mount reports where it is (eyes); the mount follows.</summary>
    internal void RiderInput(Mob mob, BedrockConnection rider, float x, float y, float z, float yaw)
    {
        if (!ClientSteered(mob.Kind) || !mob.Saddled)
            return;
        (mob.X, mob.Y, mob.Z, mob.Yaw) = (x, y - SeatHeight(mob.Kind), z, yaw);
        mob.Vx = mob.Vy = mob.Vz = 0;
    }

    // A pig or a strider under its rider goes where the rider looks while they hold the bait on a stick.
    private void Ride(Mob mob, BedrockConnection rider)
    {
        if (SteeredByLook(mob.Kind))
        {
            RideByLook(mob, rider);
            return;
        }
        if (ClientSteered(mob.Kind))
        {
            if (mob.Tamed || !TamedByRiding(mob.Kind))
                Stop(mob, null, null); // needs a saddle to be steered
            else
                Buck(mob, rider);
            return;
        }
        var bait = mob.Kind == MobKind.Pig ? "minecraft:carrot_on_a_stick" : "minecraft:warped_fungus_on_a_stick";
        if (rider.HeldItem?.Type.Name != bait)
        {
            Stop(mob, null, null);
            return;
        }
        var rad = rider.Yaw * Math.PI / 180;
        MoveTowards(mob, mob.X - Math.Sin(rad) * 4, mob.Y, mob.Z + Math.Cos(rad) * 4, mob.Kind.Speed * 0.45 * 1.2, pathfind: false);
    }

    internal static double Distance2(Mob mob, BedrockConnection player)
    {
        var dy = player.Position.Y - BedrockConnection.EyeHeight - mob.Y;
        return Distance2(mob, player.Position.X, player.Position.Z) + dy * dy;
    }

    private static double Distance2(Mob mob, double x, double z) => (mob.X - x) * (mob.X - x) + (mob.Z - z) * (mob.Z - z);
}

/// <summary>Which blocks entities collide with.</summary>
public static class BlockPhysics
{
    private static readonly FrozenSet<string> Passable = new[]
    {
        "minecraft:air", "minecraft:water", "minecraft:flowing_water", "minecraft:lava", "minecraft:flowing_lava",
        "minecraft:short_grass", "minecraft:tall_grass", "minecraft:fern", "minecraft:large_fern", "minecraft:deadbush",
        "minecraft:dandelion", "minecraft:poppy", "minecraft:blue_orchid", "minecraft:allium", "minecraft:azure_bluet",
        "minecraft:red_tulip", "minecraft:orange_tulip", "minecraft:white_tulip", "minecraft:pink_tulip", "minecraft:oxeye_daisy",
        "minecraft:cornflower", "minecraft:lily_of_the_valley", "minecraft:sunflower", "minecraft:lilac", "minecraft:rose_bush",
        "minecraft:peony", "minecraft:reeds", "minecraft:snow_layer", "minecraft:brown_mushroom", "minecraft:red_mushroom",
        "minecraft:vine", "minecraft:torch", "minecraft:wheat", "minecraft:waterlily",
        "minecraft:rail", "minecraft:golden_rail", "minecraft:detector_rail", "minecraft:activator_rail",
    }.ToFrozenSet();

    // Every block without a collision box (buttons, signs, wire, plates, corals...), from the block data.
    private static readonly FrozenSet<string> NoCollision = LoadNoCollision();

    private static FrozenSet<string> LoadNoCollision()
    {
        using var reader = new StreamReader(typeof(BlockPhysics).Assembly.GetManifestResourceStream("block_physics.tsv")
                                            ?? throw new InvalidOperationException("block_physics.tsv resource is missing."));
        var names = new HashSet<string>();
        while (reader.ReadLine() is { } line)
            if (line.Split('\t') is [var name, "0", ..] && !name.EndsWith("piston_arm_collision"))
                names.Add(name);
        return names.ToFrozenSet();
    }

    // Worked out once per block state (0 unknown, 1 no, 2 yes): it is asked millions of times (collisions, paths).
    private static byte[] _solid = [];

    public static bool IsSolid(BlockType? block)
    {
        if (block is null)
            return false;
        var table = _solid;
        if (block.Id >= table.Length)
        {
            var grown = new byte[Math.Max(Blocks.Count, block.Id + 1)];
            Array.Copy(table, grown, table.Length);
            _solid = table = grown;
        }
        ref var known = ref table[block.Id];
        if (known == 0)
            known = !block.IsAir && !Passable.Contains(block.Name) && !NoCollision.Contains(block.Name) && !block.Name.EndsWith("_sapling") ? (byte)2 : (byte)1;
        return known == 2;
    }

    // --- Real shapes ---

    private const double Epsilon = 1e-4; // items and orbs move in floats
    private static readonly double[][] FullCube = [[0, 0, 0, 1, 1, 1]], NoBox = [];
    private static readonly Lazy<Dictionary<string, double[][][]>> Shapes = new(LoadShapes);
    private static double[][]?[] _boxes = [];

    // Per name, the boxes of each state in the order of their text, or one entry for all of them.
    private static Dictionary<string, double[][][]> LoadShapes()
    {
        var shapes = new List<double[][]>();
        var blocks = new Dictionary<string, double[][][]>();
        foreach (var line in System.Text.Encoding.UTF8.GetString(Items.Resource("block_shapes.tsv")).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            if (line[0] == '=')
                shapes.Add(line == "=-" ? NoBox : [.. line[1..].Split(';').Select(b => b.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray())]);
            else if (line[0] != '#' && line.Split('\t') is [var name, var ids])
                blocks[name] = [.. ids.Split(',').Select(i => shapes[int.Parse(i)])];
        return blocks;
    }

    /// <summary>The collision boxes of a block state (minX, minY, minZ, maxX, maxY, maxZ), as the client has them.</summary>
    internal static double[][] Boxes(BlockType? block)
    {
        if (block is null)
            return NoBox;
        if (block.Id >= _boxes.Length)
            Array.Resize(ref _boxes, Math.Max(Blocks.Count, block.Id + 1));
        return _boxes[block.Id] ??= FindBoxes(block);
    }

    private static double[][] FindBoxes(BlockType block)
    {
        if (!IsSolid(block) && block.Name != "minecraft:snow_layer")
            return NoBox;
        if (Game.Custom.Blocks.CustomBlockRegistry.Get(block.Name) is { } custom)
            return custom.Components.Values.OfType<Game.Custom.Blocks.CollisionBoxBlockComponent>().FirstOrDefault() switch
            {
                { Enabled: false } => NoBox,
                // Pixels, x and z from the middle of the block.
                { Origin: { Length: 3 } o, Size: { Length: 3 } s } =>
                    [[(o[0] + 8) / 16, o[1] / 16, (o[2] + 8) / 16, (o[0] + 8 + s[0]) / 16, (o[1] + s[1]) / 16, (o[2] + 8 + s[2]) / 16]],
                _ => FullCube,
            };
        // Climbed from the inside by the client, but mobs stand on it.
        if (block.Name == "minecraft:scaffolding" || !Shapes.Value.TryGetValue(block.Name, out var states))
            return FullCube;
        if (states.Length == 1)
            return states[0];
        var ordered = Blocks.StatesOf(block.Name).OrderBy(b => b.Key, StringComparer.Ordinal).ToList();
        if (ordered.Count != states.Length)
            return FullCube; // the table is of another version
        for (var i = 0; i < states.Length; i++)
            _boxes[ordered[i].Id] = states[i];
        return _boxes[block.Id]!;
    }

    // The top of the highest block box that meets this one (feet in the middle at y), or null.
    private static double? Top(World world, double x, double y, double z, double half, double height, bool any = false)
    {
        double? top = null;
        for (var bx = (int)Math.Floor(x - half); bx <= (int)Math.Floor(x + half); bx++)
        for (var bz = (int)Math.Floor(z - half); bz <= (int)Math.Floor(z + half); bz++)
        for (var by = (int)Math.Floor(y) - 1; by <= (int)Math.Floor(y + height); by++) // one lower: fences are 1.5 high
            foreach (var b in Boxes(world.GetBlock(bx, by, bz)))
                if (x + half > bx + b[0] + Epsilon && x - half < bx + b[3] - Epsilon && z + half > bz + b[2] + Epsilon && z - half < bz + b[5] - Epsilon
                    && y + height > by + b[1] + Epsilon && y < by + b[4] - Epsilon)
                {
                    if (any)
                        return by + b[4];
                    top = Math.Max(top ?? double.MinValue, by + b[4]);
                }
        return top;
    }

    /// <summary>True when the point is inside one of the boxes of its block.</summary>
    internal static bool Inside(World world, double x, double y, double z)
    {
        int bx = (int)Math.Floor(x), by = (int)Math.Floor(y), bz = (int)Math.Floor(z);
        foreach (var b in Boxes(world.GetBlock(bx, by, bz)))
            if (x >= bx + b[0] && x <= bx + b[3] && y >= by + b[1] && y <= by + b[4] && z >= bz + b[2] && z <= bz + b[5])
                return true;
        return false;
    }

    /// <summary>True when an entity with its feet at (x, y, z) would be inside a block.</summary>
    internal static bool Blocked(World world, double x, double y, double z, double half, double height) => Top(world, x, y, z, half, height, any: true) is not null;

    /// <summary>Where an entity falling from <paramref name="from"/> to y stops: on the block it meets. One already inside a block goes on top when there is room, else stays.</summary>
    internal static double Land(World world, double x, double y, double z, double from, double half, double height) =>
        Top(world, x, y, z, half, height) is { } top && (top <= from + Epsilon || top <= from + 1 && !Blocked(world, x, top, z, half, height)) ? top : from;

    /// <summary>The height reached by walking onto something at most 0.5625 high (slab, carpet, bed), or null.</summary>
    internal static double? StepUp(World world, double x, double y, double z, double vx, double vz, double half, double height) =>
        Top(world, x + vx, y, z + vz, half, height) is { } top && top <= y + 0.5625 + Epsilon
        && !Blocked(world, x, top, z, half, height) && !Blocked(world, x + vx, top, z + vz, half, height) ? top : null;

    internal enum Path : byte { Unknown, Free, Low, Floor, Wall }

    private static Path[] _paths = [];

    /// <summary>What a block is for a mob looking for its way: free, low enough to walk on in its own cell, a floor for the cell above, or a wall.</summary>
    internal static Path PathOf(BlockType block)
    {
        if (block.Id >= _paths.Length)
            Array.Resize(ref _paths, Math.Max(Blocks.Count, block.Id + 1));
        ref var known = ref _paths[block.Id];
        if (known == Path.Unknown)
        {
            // Only the middle counts: an open door stands on the side. A closed one too, but it is in the way.
            var middle = Boxes(block).Where(b => b[0] < 0.8 && b[3] > 0.2 && b[2] < 0.8 && b[5] > 0.2).ToList();
            var top = middle.Count == 0 ? 0 : middle.Max(b => b[4]);
            known = block.Name.EndsWith("_door") && Convert.ToInt32(block.States.GetValueOrDefault("open_bit", (byte)0)) == 0 || top > 1 ? Path.Wall
                : top == 0 ? Path.Free : top <= 0.5625 ? Path.Low : Path.Floor;
        }
        return known;
    }
}
