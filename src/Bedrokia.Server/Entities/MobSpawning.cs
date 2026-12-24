using Bedrokia.Server.Core;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

internal enum SpawnMedium { Ground, Water, Lava, Air }

/// <summary>Where and how often a mob spawns by itself (values of Mojang's 1.26.70 spawn rules).</summary>
internal sealed record SpawnRule(MobKind Kind, int Weight, int Min, int Max, bool Surface, bool Cave, Func<VanillaBiome, bool> Biome)
{
    public SpawnMedium Medium { get; init; }

    /// <summary>At most this many of the kind around a player (0: only the cap of its category).</summary>
    public int Density { get; init; }
    public int MinY { get; init; } = int.MinValue;
    public int MaxY { get; init; } = int.MaxValue;

    /// <summary>Spawns whatever the light (most Nether mobs, slimes in swamps have their own rule).</summary>
    public bool AnyLight { get; init; }

    /// <summary>Blocks it spawns on; null: grass for animals, any full block for the others.</summary>
    public string[]? On { get; init; }

    /// <summary>Another kind takes its place this often (zombies: 5 % zombie villagers).</summary>
    public (MobKind Kind, double Chance)? Instead { get; init; }
}

public sealed partial class MobManager
{
    // Vanilla spawns 24 to 44 blocks from the players (simulation distance 4, what fits our active range); fish from 12 to 32.
    private const int SpawnMin = 24, SpawnMax = 44, FishMin = 12, FishMax = 32, FishDespawn = 40;

    // Caps in the 9x9 chunks around a player. ponytail: the 200 mobs of the whole world are not capped; crowds share these.
    private const int CapRange = 72, MonsterSurfaceCap = 8, MonsterCaveCap = 16, AnimalCap = 4, FishCap = 36, BatCap = 2;

    private enum Population { Monster, Animal, Fish, Ambient }

    private static Population PopulationOf(MobKind kind) =>
        kind.Hostile ? Population.Monster
        : kind == MobKind.Bat ? Population.Ambient
        : IsFish(kind) || kind == MobKind.Axolotl ? Population.Fish
        : Population.Animal;

    private static bool IsFish(MobKind kind) =>
        kind == MobKind.Cod || kind == MobKind.Salmon || kind == MobKind.Pufferfish || kind == MobKind.TropicalFish;

    private static readonly string[] Snowy = ["minecraft:grass_block", "minecraft:snow", "minecraft:sand", "minecraft:snow_layer"],
        Mountain = ["minecraft:stone", "minecraft:granite", "minecraft:polished_granite", "minecraft:diorite", "minecraft:polished_diorite",
            "minecraft:andesite", "minecraft:polished_andesite", "minecraft:snow", "minecraft:powder_snow", "minecraft:snow_layer",
            "minecraft:packed_ice", "minecraft:gravel"],
        Mesa = ["minecraft:grass_block", "minecraft:red_sand", "minecraft:coarse_dirt", "minecraft:brown_terracotta", "minecraft:hardened_clay",
            "minecraft:orange_terracotta", "minecraft:light_gray_terracotta", "minecraft:red_terracotta", "minecraft:white_terracotta",
            "minecraft:yellow_terracotta"],
        BatStone = ["minecraft:stone", "minecraft:granite", "minecraft:diorite", "minecraft:andesite", "minecraft:tuff", "minecraft:deepslate"];

    internal static readonly SpawnRule[] Rules = BuildRules();

    private static SpawnRule[] BuildRules()
    {
        static bool T(VanillaBiome b, string tag) => b.Tags.Contains(tag);
        static bool Monsters(VanillaBiome b) => T(b, "monster") || T(b, "ice_plains") || T(b, "ice");
        static bool Frozen(VanillaBiome b) => T(b, "frozen");
        static bool Swamp(VanillaBiome b) => T(b, "swamp") || T(b, "mangrove_swamp");
        static bool Ocean(VanillaBiome b) => T(b, "ocean");
        static bool Warm(VanillaBiome b) => Ocean(b) && (T(b, "warm") || T(b, "lukewarm"));
        static bool Farm(VanillaBiome b) => T(b, "animal");
        static bool Peaks(VanillaBiome b) => T(b, "meadow") || T(b, "cherry_grove");

        return
        [
            // Overworld monsters: the surface at night, caves at any time.
            new(MobKind.Zombie, 100, 2, 4, true, true, b => Monsters(b) && !T(b, "desert")) { Instead = (MobKind.ZombieVillager, 0.05) },
            new(MobKind.Husk, 240, 2, 4, true, false, b => T(b, "desert")),
            new(MobKind.Zombie, 100, 2, 4, false, true, b => T(b, "desert")) { Instead = (MobKind.ZombieVillager, 0.05) },
            new(MobKind.Skeleton, 80, 1, 2, true, true, b => Monsters(b) && !Frozen(b) && !T(b, "mangrove_swamp")),
            new(MobKind.Stray, 120, 1, 2, true, false, b => Frozen(b) && !Ocean(b)),
            new(MobKind.Skeleton, 80, 1, 2, false, true, Frozen),
            new(MobKind.Frostbite, 50, 2, 4, true, true, b => T(b, "ice_caves")),
            new(MobKind.Frostbite, 45, 2, 4, true, false, b => T(b, "frozen_peaks") || T(b, "ice_plains") && T(b, "mutated")),
            new(MobKind.Frostbite, 25, 2, 4, true, false, b => T(b, "ice_plains") && !T(b, "mutated") || T(b, "jagged_peaks") || T(b, "snowy_slopes")),
            new(MobKind.Bogged, 40, 1, 2, true, false, Swamp),
            new(MobKind.Parched, 40, 1, 2, true, false, b => T(b, "desert")),
            new(MobKind.CamelHusk, 25, 1, 1, true, false, b => T(b, "desert")) { On = ["minecraft:sand"] },
            new(MobKind.Creeper, 100, 1, 1, true, true, Monsters) { Density = 5 },
            new(MobKind.Spider, 100, 1, 1, true, true, Monsters),
            new(MobKind.Enderman, 10, 1, 2, true, true, Monsters),
            new(MobKind.Witch, 5, 1, 1, true, true, Monsters),
            new(MobKind.Slime, 100, 1, 1, true, true, b => Monsters(b) || Swamp(b)) { AnyLight = true },
            new(MobKind.ZombieHorse, 5, 1, 1, true, false, b => T(b, "savanna") || T(b, "plains") || T(b, "ice_plains")) { On = ["minecraft:grass_block"] },
            new(MobKind.Drowned, 100, 2, 4, true, false, Ocean) { Medium = SpawnMedium.Water, Density = 5 },
            new(MobKind.Drowned, 5, 1, 1, true, false, b => T(b, "river")) { Medium = SpawnMedium.Water, Density = 2 },
            new(MobKind.SulfurCube, 150, 2, 4, false, true, b => T(b, "sulfur_caves")) { AnyLight = true, On = ["minecraft:sulfur", "minecraft:cinnabar"] },
            new(MobKind.Bat, 10, 8, 8, false, true, b => T(b, "overworld") && !T(b, "deep_dark")) { On = BatStone },

            // Animals: on grass, in the daylight.
            new(MobKind.Sheep, 12, 2, 3, true, false, Farm),
            new(MobKind.Sheep, 2, 2, 4, true, false, Peaks),
            new(MobKind.Pig, 10, 1, 3, true, false, b => Farm(b) || T(b, "cherry_grove")),
            new(MobKind.Chicken, 10, 2, 4, true, false, Farm),
            new(MobKind.Cow, 8, 2, 3, true, false, Farm),
            new(MobKind.Horse, 4, 2, 6, true, false, b => T(b, "plains")),
            new(MobKind.Horse, 1, 2, 6, true, false, b => T(b, "savanna")),
            new(MobKind.Donkey, 1, 1, 3, true, false, b => T(b, "plains")),
            new(MobKind.Donkey, 1, 1, 1, true, false, b => T(b, "savanna")),
            new(MobKind.Donkey, 1, 1, 2, true, false, b => T(b, "meadow")),
            new(MobKind.Llama, 5, 4, 6, true, false, b => T(b, "extreme_hills")),
            new(MobKind.Llama, 8, 4, 4, true, false, b => T(b, "savanna")),
            new(MobKind.Wolf, 8, 4, 4, true, false, b => T(b, "taiga") && !T(b, "mega")),
            new(MobKind.Wolf, 8, 2, 4, true, false, b => T(b, "mega")),
            new(MobKind.Wolf, 5, 4, 4, true, false, b => T(b, "forest") && !T(b, "birch") && !T(b, "taiga") && !T(b, "roofed") && !T(b, "mutated") && !T(b, "mountain")),
            new(MobKind.Wolf, 8, 4, 8, true, false, b => T(b, "savanna") && T(b, "plateau")),
            new(MobKind.Wolf, 8, 2, 4, true, false, b => T(b, "jungle") && T(b, "edge")),
            new(MobKind.Wolf, 1, 1, 1, true, false, b => T(b, "grove")) { On = Snowy },
            new(MobKind.Fox, 8, 2, 4, true, false, b => T(b, "taiga")),
            new(MobKind.Fox, 4, 2, 4, true, false, b => T(b, "grove")) { On = Snowy },
            new(MobKind.Rabbit, 4, 2, 3, true, false, b => T(b, "taiga") && !T(b, "mega") || Frozen(b) && !Ocean(b) || T(b, "desert") || T(b, "flower_forest")) { On = Snowy },
            new(MobKind.Rabbit, 8, 2, 3, true, false, b => T(b, "grove")) { On = Snowy },
            new(MobKind.Rabbit, 2, 2, 6, true, false, Peaks),
            new(MobKind.Goat, 5, 1, 3, true, false, b => T(b, "snowy_slopes") || T(b, "jagged_peaks") || T(b, "frozen_peaks")) { On = Mountain },
            new(MobKind.Ocelot, 30, 1, 2, true, false, b => T(b, "jungle")),
            new(MobKind.Parrot, 40, 1, 2, true, false, b => T(b, "jungle")) { On = ["minecraft:grass_block", "leaves"] },
            new(MobKind.Panda, 10, 1, 2, true, false, b => T(b, "jungle") && !T(b, "bamboo")),
            new(MobKind.Panda, 40, 1, 2, true, false, b => T(b, "bamboo")),
            new(MobKind.PolarBear, 1, 1, 2, true, false, b => Frozen(b) && !Ocean(b)) { On = Snowy },
            new(MobKind.PolarBear, 5, 1, 2, true, false, b => Frozen(b) && Ocean(b)) { On = ["minecraft:ice"] },
            new(MobKind.Armadillo, 10, 2, 3, true, false, b => T(b, "savanna")) { On = Mesa },
            new(MobKind.Armadillo, 2, 1, 2, true, false, b => T(b, "mesa")) { On = Mesa }, // weight 6, one time in 3
            new(MobKind.Camel, 1, 1, 1, true, false, b => T(b, "desert")) { On = ["minecraft:sand", "minecraft:red_sand", "minecraft:sandstone"] },
            new(MobKind.Mooshroom, 8, 4, 8, true, false, b => T(b, "mooshroom_island")) { On = ["minecraft:mycelium"] },
            new(MobKind.Frog, 10, 2, 5, true, false, Swamp) { AnyLight = true, On = ["minecraft:grass_block", "minecraft:mud", "minecraft:mangrove_roots", "minecraft:muddy_mangrove_roots"] },
            new(MobKind.Turtle, 8, 2, 6, true, false, b => T(b, "beach") && T(b, "warm")) { On = ["minecraft:sand"], MinY = 60, MaxY = 67 },
            new(MobKind.Bee, 10, 1, 1, true, false, b => T(b, "plains") || T(b, "flower_forest")),

            // Water.
            new(MobKind.Squid, 8, 2, 4, true, false, Ocean) { Medium = SpawnMedium.Water, Density = 4 },
            new(MobKind.Squid, 8, 2, 4, true, false, b => T(b, "river")) { Medium = SpawnMedium.Water, Density = 2 },
            new(MobKind.Dolphin, 7, 3, 5, true, false, b => Ocean(b) && !Frozen(b) && !T(b, "cold")) { Medium = SpawnMedium.Water, Density = 5, MinY = 0, MaxY = 64 },
            new(MobKind.Nautilus, 25, 1, 1, true, false, Ocean) { Medium = SpawnMedium.Water, Density = 5, MinY = 38, MaxY = 58 },
            new(MobKind.Cod, 75, 4, 7, true, false, b => Ocean(b) && !Warm(b)) { Medium = SpawnMedium.Water, Density = 20, MinY = 0, MaxY = 64 },
            new(MobKind.Salmon, 26, 3, 5, true, false, b => Ocean(b) && !Warm(b)) { Medium = SpawnMedium.Water, Density = 10, MinY = 0, MaxY = 64 },
            new(MobKind.Salmon, 16, 3, 5, true, false, b => T(b, "river")) { Medium = SpawnMedium.Water, Density = 4, MinY = 50, MaxY = 64 },
            new(MobKind.Pufferfish, 25, 3, 5, true, false, b => Ocean(b) && T(b, "warm")) { Medium = SpawnMedium.Water, Density = 3, MinY = 0, MaxY = 64 },
            new(MobKind.Pufferfish, 13, 3, 5, true, false, b => Ocean(b) && T(b, "lukewarm")) { Medium = SpawnMedium.Water, Density = 3, MinY = 0, MaxY = 64 },
            new(MobKind.TropicalFish, 75, 3, 5, true, false, Warm) { Medium = SpawnMedium.Water, Density = 20, MinY = 0, MaxY = 64 },
            new(MobKind.SquidGlow, 10, 2, 4, false, true, b => T(b, "overworld")) { Medium = SpawnMedium.Water, MinY = -64, MaxY = 30 },

            // Nether (all of it counts as a cave).
            new(MobKind.ZombiePigman, 100, 2, 4, false, true, b => T(b, "spawn_zombified_piglin")),
            new(MobKind.ZombiePigman, 1, 2, 4, false, true, b => T(b, "spawn_few_zombified_piglins")),
            new(MobKind.Piglin, 5, 2, 4, false, true, b => T(b, "spawn_piglin")) { AnyLight = true },
            new(MobKind.Piglin, 15, 4, 4, false, true, b => T(b, "spawn_few_piglins")) { AnyLight = true },
            new(MobKind.Hoglin, 20, 4, 4, false, true, b => T(b, "crimson_forest")) { AnyLight = true, Density = AnimalCap },
            new(MobKind.MagmaCube, 10, 1, 4, false, true, b => T(b, "spawn_magma_cubes")) { AnyLight = true },
            new(MobKind.MagmaCube, 100, 2, 5, false, true, b => T(b, "spawn_many_magma_cubes")) { AnyLight = true },
            new(MobKind.Enderman, 6, 1, 1, false, true, b => T(b, "spawn_endermen") && !T(b, "warped_forest")) { AnyLight = true },
            new(MobKind.Enderman, 10, 1, 1, false, true, b => T(b, "warped_forest")) { AnyLight = true },
            new(MobKind.Skeleton, 80, 1, 2, false, true, b => T(b, "soulsand_valley")),
            new(MobKind.Ghast, 40, 1, 1, false, true, b => T(b, "spawn_ghast")) { AnyLight = true, Density = 2, Medium = SpawnMedium.Air },
            new(MobKind.Strider, 20, 2, 4, false, true, b => T(b, "nether")) { AnyLight = true, Density = 3, Medium = SpawnMedium.Lava },
        ];
    }

    private static readonly Dictionary<int, SpawnRule[]> RulesByBiome = [];

    internal static SpawnRule[] RulesOf(VanillaBiome biome) =>
        RulesByBiome.TryGetValue(biome.Id, out var rules) ? rules : RulesByBiome[biome.Id] = Rules.Where(r => r.Biome(biome)).ToArray();

    private readonly List<(int Y, SpawnMedium Medium)> _spots = [];

    /// <summary>One try around <paramref name="player"/>: a random column, its surface, then one of the caves under it.</summary>
    internal void TrySpawnNaturally(World world, BedrockConnection player)
    {
        if (!server.Config.SpawnAnimals && !server.Config.SpawnMonsters)
            return;
        int x = (int)Math.Floor(player.Position.X) + _random.Next(-SpawnMax, SpawnMax + 1),
            z = (int)Math.Floor(player.Position.Z) + _random.Next(-SpawnMax, SpawnMax + 1);
        if (BiomeAt(world, x, z) is not { } biome || RulesOf(biome) is not { Length: > 0 } rules)
            return;

        // The column from the top: floors, water and lava with room above. Only the first one is the surface.
        _spots.Clear();
        var nether = world.Dimension == 1;
        var top = nether ? 122 : Chunk.MaxY - 3; // under the Nether's roof
        var above = Room(world.GetBlock(x, top + 1, z));
        var previous = world.GetBlock(x, top + 1, z);
        var surface = !nether;
        (int Y, SpawnMedium Medium)? open = null;
        for (var y = top; y > Chunk.MinY; y--)
        {
            var block = world.GetBlock(x, y, z);
            if (block is null)
                return;
            var water = block == Blocks.Water || block.Name == "minecraft:flowing_water";
            var lava = block.Name is "minecraft:lava" or "minecraft:flowing_lava";
            SpawnMedium? medium = previous is null || !above ? null
                : water && previous.IsAir ? SpawnMedium.Water
                : lava && previous.IsAir ? SpawnMedium.Lava
                : !Room(block) && !water && !lava && BlockPhysics.IsSolid(block) ? SpawnMedium.Ground : null;
            if (medium is { } found)
            {
                var at = (found == SpawnMedium.Ground ? y + 1 : y, found);
                if (surface)
                    open = at;
                else
                    _spots.Add(at);
            }
            if (surface && !block.IsAir && (medium is not null || !Room(block)))
                surface = false;
            above = Room(block);
            previous = block;
        }
        if (open is { } sky)
            TrySpawnAt(world, player, rules, x, sky.Y, z, sky.Medium, cave: false);
        if (_spots.Count > 0)
        {
            var (y, medium) = _spots[_random.Next(_spots.Count)];
            TrySpawnAt(world, player, rules, x, y, z, medium, cave: true);
        }
    }

    private static bool Room(BlockType? block) => block is not null && !BlockPhysics.IsSolid(block) && !Fluids.IsLiquid(block);

    private void TrySpawnAt(World world, BedrockConnection player, SpawnRule[] rules, int x, int y, int z, SpawnMedium medium, bool cave)
    {
        var config = server.Config;
        var monsters = config.SpawnMonsters && config.Difficulty != Difficulty.Peaceful;
        if (medium == SpawnMedium.Water)
        {
            var depth = 1;
            while (depth < 24 && WaterAt(world, x, y - depth, z))
                depth++;
            y -= _random.Next(depth);
        }
        var total = 0;
        foreach (var rule in rules)
            if (Fits(rule))
                total += rule.Weight;
        if (total == 0)
            return;
        var roll = _random.Next(total);
        SpawnRule? picked = null;
        foreach (var rule in rules)
            if (Fits(rule) && (roll -= rule.Weight) < 0)
            {
                picked = rule;
                break;
            }
        if (picked is null || !RoomFor(world, player, picked, cave))
            return;

        var fish = IsFish(picked.Kind);
        double min = fish ? FishMin : SpawnMin, max = fish ? FishMax : SpawnMax;
        var near = false;
        foreach (var p in _playerScratch)
        {
            if (p.World != world)
                continue;
            double dx = p.Position.X - x, dy = p.Position.Y - y, dz = p.Position.Z - z;
            var d2 = dx * dx + dy * dy + dz * dz;
            if (d2 < min * min)
                return;
            near |= d2 <= max * max;
        }
        if (!near)
            return;

        if (picked.Kind == MobKind.Slime && !SlimesHere(world, x, y, z, cave))
            return;
        var herd = _random.Next(picked.Min, picked.Max + 1);
        for (var i = 0; i < herd; i++)
        {
            int sx = x + (i == 0 ? 0 : _random.Next(5) - 2), sz = z + (i == 0 ? 0 : _random.Next(5) - 2);
            if (SpotFor(world, picked, sx, y, sz, cave) is not { } sy)
                continue;
            var kind = picked.Instead is { } other && _random.NextDouble() < other.Chance ? other.Kind : picked.Kind;
            if (Spawn(kind, sx + 0.5, sy, sz + 0.5, world) is not { } mob)
                continue;
            mob.Persistent = false; // goes away far from the players, until it is fed, named, leashed or tamed
            mob.Cave = cave;
            if (_random.NextDouble() < BabyChance(kind))
                MakeBaby(mob);
        }

        bool Fits(SpawnRule rule) => (cave ? rule.Cave : rule.Surface) && (rule.Kind.Hostile ? monsters : config.SpawnAnimals)
            && (rule.Medium == medium || rule.Medium == SpawnMedium.Air && medium == SpawnMedium.Ground) && y >= rule.MinY && y <= rule.MaxY;
    }

    // The caps of its category and of its own kind around the player.
    private bool RoomFor(World world, BedrockConnection player, SpawnRule rule, bool cave)
    {
        var population = PopulationOf(rule.Kind);
        int all = 0, same = 0;
        foreach (var m in _mobs)
        {
            if (m.World != world || m.Dead || Distance2(m, player) >= CapRange * CapRange)
                continue;
            if (m.Kind == rule.Kind)
                same++;
            if (m.Cave == cave && PopulationOf(m.Kind) == population)
                all++;
        }
        var cap = population switch
        {
            Population.Monster => cave ? MonsterCaveCap : MonsterSurfaceCap,
            Population.Fish => FishCap,
            Population.Ambient => BatCap,
            _ => AnimalCap,
        };
        // The fuller, the rarer.
        return all < cap && (rule.Density == 0 || _random.Next(rule.Density) >= same);
    }

    // The height it spawns at in this column (the herd spreads over uneven ground), or null: wrong block, no room, wrong light.
    private static int? SpotFor(World world, SpawnRule rule, int x, int y, int z, bool cave)
    {
        var height = (int)Math.Ceiling(rule.Kind.Height * rule.Kind.Scale);
        var night = !Daylight(world);
        night |= rule.Medium == SpawnMedium.Water && WaterAt(world, x, y + 8, z); // eight blocks of water leave a light of 7
        if (rule.Medium == SpawnMedium.Water)
            return WaterAt(world, x, y, z) && (height < 2 || WaterAt(world, x, y + 1, z))
                   && (rule.Kind != MobKind.Drowned || Dark(world, x, y, z, night, nether: false)) ? y : null;
        if (rule.Medium == SpawnMedium.Lava)
            return world.GetBlock(x, y, z)?.Name is "minecraft:lava" or "minecraft:flowing_lava" && world.GetBlock(x, y + 1, z) is { IsAir: true } ? y : null;
        if (rule.Medium == SpawnMedium.Air)
        {
            for (var dx = -2; dx <= 2; dx += 2)
            for (var dy = 2; dy <= 6; dy += 2)
            for (var dz = -2; dz <= 2; dz += 2)
                if (world.GetBlock(x + dx, y + dy, z + dz) is not { IsAir: true })
                    return null;
            return y + 2;
        }
        if (FindFloor(world, x, y + 2, z, 5, height) is not { } feet)
            return null;
        var ground = world.GetBlock(x, feet - 1, z)!;
        var animal = !rule.Kind.Hostile && rule.Kind != MobKind.Bat;
        var on = rule.On ?? (animal ? ["minecraft:grass_block"] : null);
        if (on is not null ? !on.Any(name => ground.Name == name || name == "leaves" && ground.Name.Contains("leaves")) : !MonsterGround(ground))
            return null;
        if (world.Dimension == 1 && ground.Name is "minecraft:nether_wart_block" or "minecraft:shroomlight")
            return null;
        if (rule.AnyLight)
            return feet;
        // Light 7 to 15 for animals (the zombie horse and the camel husk are out at night), 0 for monsters, 11 for zombie pigmen.
        if (animal && rule.Kind != MobKind.ZombieHorse && rule.Kind != MobKind.CamelHusk)
            return !night && SkyAccess(world, x, feet, z) ? feet : null;
        if (!cave && !night || world.Dimension == 0 && !night && SkyLit(world, x, feet, z))
            return null;
        return Dark(world, x, feet, z, night, nether: rule.Kind == MobKind.ZombiePigman) ? feet : null;
    }

    // Daylight coming in from the side: under a tree or at a cave's mouth, less than 8 open blocks from the sky.
    private static bool SkyLit(World world, int x, int y, int z)
    {
        foreach (var (dx, dz) in ((int, int)[])[(1, 0), (-1, 0), (0, 1), (0, -1)])
            for (var i = 0; i < 8 && Room(world.GetBlock(x + dx * i, y, z + dz * i)); i++)
                if (SkyAccess(world, x + dx * i, y, z + dz * i))
                    return true;
        return false;
    }

    internal static bool Daylight(World world) => world.Dimension == 0 && world.Time % 24000 is < 13000 or > 23000;

    private static double Moon(World world) => (world.Time / 24000 % 8) switch { 0 => 1, 1 or 7 => 0.75, 2 or 6 => 0.5, 3 or 5 => 0.25, _ => 0 };

    // Swamps at night by the moon (more at full moon), and one chunk in ten below y 40.
    // ponytail: the client's exact slime chunk formula could not be verified, ours picks other chunks in the same proportion.
    private bool SlimesHere(World world, int x, int y, int z, bool cave)
    {
        if (cave)
            return y < 40 && SlimeChunk(x >> 4, z >> 4);
        return BiomeAt(world, x, z) is { } biome && Tagged(biome, "spawns_slimes_on_surface") && y is >= 51 and <= 69
               && !Daylight(world) && _random.NextDouble() < Moon(world) && _random.Next(2) == 0;
    }

    internal static bool SlimeChunk(int cx, int cz)
    {
        // A fixed mix: HashCode changes at every start of the server.
        var h = unchecked((uint)(cx * 374761393 + cz * 668265263));
        h = unchecked((h ^ (h >> 13)) * 1274126177);
        return (h ^ (h >> 16)) % 10 == 0;
    }

    // Chance to be born a baby (samples' spawn events).
    private static double BabyChance(MobKind kind) =>
        kind == MobKind.Rabbit ? 0.25 : kind == MobKind.Horse ? 0.2 : kind == MobKind.Llama ? 0.1
        : kind == MobKind.Zombie || kind == MobKind.Husk || kind == MobKind.Drowned || kind == MobKind.Piglin || kind == MobKind.Cow
          || kind == MobKind.Fox || kind == MobKind.Goat || kind == MobKind.Panda || kind == MobKind.Mooshroom || kind == MobKind.SulfurCube ? 0.05 : 0;

    internal static void MakeBaby(Mob mob)
    {
        mob.Baby = true;
        mob.AgeTicks = -AdultAgeTicks;
        if (mob.Kind == MobKind.SulfurCube)
            SetCubeSize(mob, small: true);
    }

    // Looks drawn at spawn: colours, coats and sizes, some by biome.
    private void Dress(Mob mob)
    {
        var kind = mob.Kind;
        var biome = mob.World is { } world ? BiomeAt(world, (int)Math.Floor(mob.X), (int)Math.Floor(mob.Z)) : null;
        bool In(string tag) => Tagged(biome, tag);
        if (kind == MobKind.Sheep)
            mob.Colour = _random.Next(100) switch { < 5 => 15, < 10 => 7, < 15 => 8, < 18 => 12, 18 => 6, _ => 0 };
        else if (kind == MobKind.Slime || kind == MobKind.MagmaCube)
            SetSize(mob, 1 << _random.Next(3));
        else if (kind == MobKind.Drowned)
            mob.Trident = _random.Next(16) == 0; // 25 in 400 (bedrock-samples)
        else if (kind == MobKind.Rabbit)
            mob.Variant = In("desert") ? 4 : In("spawns_white_rabbits") ? _random.Next(100) < 80 ? 1 : 3 : _random.Next(100) switch { < 50 => 0, < 90 => 2, _ => 5 };
        else if (kind == MobKind.Fox)
            mob.Variant = In("spawns_snow_foxes") ? 1 : 0;
        else if (kind == MobKind.Parrot)
            mob.Variant = _random.Next(5);
        else if (kind == MobKind.Llama || kind == MobKind.TraderLlama || kind == MobKind.Axolotl)
            mob.Variant = _random.Next(4);
        else if (kind == MobKind.Cat)
            mob.Variant = _random.Next(11);
        else if (kind == MobKind.Horse)
            (mob.Variant, mob.MarkVariant) = (_random.Next(7), _random.Next(5));
        else if (kind == MobKind.Goat)
            mob.Variant = _random.Next(50) == 0 ? 1 : 0;
        else if (kind == MobKind.Frog)
            mob.Variant = In("spawns_cold_variant_frogs") ? 1 : In("spawns_warm_variant_frogs") ? 2 : 0;
        else if (kind == MobKind.Wolf)
            mob.Variant = In("mega") ? In("mutated") ? 3 : 2 : In("taiga") ? In("cold") ? 1 : 0 : In("jungle") ? 4 : In("savanna") ? 6 : In("mesa") ? 7
                : In("grove") ? 5 : In("forest") ? 8 : 0;
        else if (kind == MobKind.TropicalFish)
            (mob.Variant, mob.MarkVariant, mob.Colour, mob.Colour2) = (_random.Next(2), _random.Next(6), _random.Next(15), _random.Next(15));
    }

    /// <summary>Size of a slime or a magma cube: 4 large, 2 medium, 1 small. Health 16, 4 or 1.</summary>
    internal static void SetSize(Mob mob, int size)
    {
        mob.Variant = size;
        mob.MaxHealth = mob.Health = size * size;
    }
}
