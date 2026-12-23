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
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Entities;

// Mobs made by spawner blocks (see Spawners.cs).
public sealed partial class MobManager
{
    private const int ParticlesMobBlockSpawn = 2004; // level event (gophertunnel)

    /// <summary>The kind of a full identifier ("minecraft:zombie"), or null.</summary>
    internal static MobKind? KindOf(string? id) => id is null ? null : ByFullId.GetValueOrDefault(id);

    /// <summary>One burst of a spawner: up to four mobs. False when none could spawn.</summary>
    internal bool SpawnAround(World world, int x, int y, int z, MobKind kind)
    {
        if (!(kind.Hostile ? server.Config.SpawnMonsters && server.Config.Difficulty != Difficulty.Peaceful : server.Config.SpawnAnimals))
            return false;
        // Six of its kind in the 16 x 10 x 16 blocks around it stop it.
        var near = _mobs.Count(m => m.World == world && !m.Dead && m.Kind == kind
            && Math.Abs(m.X - x) <= 8 && Math.Abs(m.Y - y) <= 5 && Math.Abs(m.Z - z) <= 8);
        var spawned = false;
        for (var i = 0; i < 4 && near < 6 && _mobs.Count < BedrokiaServer.SpawnerMobCap; i++)
        {
            // A diamond of four blocks around it, one block up or down.
            int dx = _random.Next(-4, 5), dz = _random.Next(-4, 5), dy = _random.Next(-1, 2);
            if (Math.Abs(dx) + Math.Abs(dz) > 4 || !SpawnerSpot(world, kind, x + dx, y + dy, z + dz)
                || Spawn(kind, x + dx + 0.5, y + dy, z + dz + 0.5, world) is not { } mob)
                continue;
            mob.Cave = true;
            near++;
            spawned = true;
        }
        if (spawned)
            server.BroadcastIn(world, Packets.LevelEvent(ParticlesMobBlockSpawn, x, y, z, 0));
        return spawned;
    }

    /// <summary>One mob of a trial spawner, which spawns in any light; it stays until it is killed.</summary>
    internal Mob? SpawnTrialMob(World world, int x, int y, int z, MobKind kind)
    {
        for (var i = 0; i < 10 && _mobs.Count < BedrokiaServer.SpawnerMobCap; i++)
        {
            int bx = x + _random.Next(-4, 5), bz = z + _random.Next(-4, 5), by = y + _random.Next(-1, 2);
            if (!SpawnerSpot(world, kind, bx, by, bz, anyLight: true) || Spawn(kind, bx + 0.5, by, bz + 0.5, world) is not { } mob)
                continue;
            mob.Persistent = true;
            return mob;
        }
        return null;
    }

    // Room for its box (no ground needed), water for swimmers, and the dark for monsters.
    // ponytail: animals spawn in any light; vanilla wants 7 for some of them.
    private static bool SpawnerSpot(World world, MobKind kind, int x, int y, int z, bool anyLight = false)
    {
        var half = kind.Width * kind.Scale / 2 - 0.01;
        for (var bx = (int)Math.Floor(x + 0.5 - half); bx <= (int)Math.Floor(x + 0.5 + half); bx++)
        for (var bz = (int)Math.Floor(z + 0.5 - half); bz <= (int)Math.Floor(z + 0.5 + half); bz++)
        for (var by = y; by < y + Math.Ceiling(kind.Height * kind.Scale); by++)
            if (world.GetBlock(bx, by, bz) is not { } block || BlockPhysics.IsSolid(block)
                || Fluids.IsLiquid(block) && (kind.Movement != MobMovement.Swim || block.Name.EndsWith("lava")))
                return false;
        if (kind.Movement == MobMovement.Swim)
            return WaterAt(world, x, y, z);
        if (!kind.Hostile || anyLight)
            return true;
        var night = !Daylight(world);
        if (world.Dimension == 0 && !night && SkyLit(world, x, y, z))
            return false;
        // Blazes and silverfish: any light under 12.
        return Dark(world, x, y, z, night, nether: false)
            || (kind == MobKind.Blaze || kind == MobKind.Silverfish) && (night || !SkyAccess(world, x, y, z)) && Dark(world, x, y, z, night, nether: true);
    }
}
