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
using Bedrokia.Server.Game;

namespace Bedrokia.Server;

// Monster spawners. Rules from minecraft.wiki (Bedrock); NBT names and types as Geyser (MIT) sends them,
// translator/level/block/entity/SpawnerBlockEntityTranslator.java.
public sealed partial class BedrokiaServer
{
    private const int SpawnerStep = 10; // ticks between two looks at the spawners

    // Vanilla's limit on the mobs of a world: spawners stop there, whatever the number of farms.
    internal const int SpawnerMobCap = 200;

    private readonly HashSet<(World World, long Chunk)> _spawnerChunks = [];

    /// <summary>The spawners and vaults in the chunks next to a player; the others sleep.</summary>
    internal void TickSpawners()
    {
        if (CurrentTick % SpawnerStep != 0)
            return;
        _spawnerChunks.Clear();
        for (var i = 0; i < _players.Count; i++)
        {
            var player = _players[i];
            if (!player.IsInGame)
                continue;
            var (cx, cz) = player.ChunkPosition;
            for (var dx = -1; dx <= 1; dx++)
            for (var dz = -1; dz <= 1; dz++)
            {
                if (player.World.LoadedChunk(cx + dx, cz + dz) is not { Spawners.Count: > 0 } chunk
                    || !_spawnerChunks.Add((player.World, BlockPos.Pack(cx + dx, 0, cz + dz))))
                    continue;
                foreach (var packed in chunk.Spawners.ToArray())
                {
                    var (x, y, z) = BlockPos.Unpack(packed);
                    TickSpawner(player.World, (chunk.X << 4) + x, y, (chunk.Z << 4) + z);
                }
            }
        }
    }

    private void TickSpawner(World world, int x, int y, int z)
    {
        switch (world.GetBlockEntity(x, y, z))
        {
            case { Id: "MobSpawner" } entity: TickMobSpawner(world, x, y, z, entity); break;
            case { Id: "TrialSpawner" } entity: TickTrialSpawner(world, x, y, z, entity); break;
            case { Id: "Vault" } entity: TickVault(world, x, y, z, entity); break;
        }
    }

    private void TickMobSpawner(World world, int x, int y, int z, BlockEntity entity)
    {
        if (SpawnerKind(entity) is not { } kind || !PlayersNear(world, x, y, z, 16).Any())
            return;
        // CookTicks: the ticks left before it spawns (saved, and not sent to anyone).
        if ((entity.CookTicks -= SpawnerStep) > 0)
            return;
        // Nothing fitted: another try in a second, not at every look.
        entity.CookTicks = Mobs.SpawnAround(world, x, y, z, kind) ? Random.Shared.Next(200, 800) : 20;
        world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
    }

    internal static MobKind? SpawnerKind(BlockEntity entity) => MobManager.KindOf(entity.Data.GetValueOrDefault("EntityIdentifier") as string);

    /// <summary>The living players less than <paramref name="range"/> blocks from the middle of a block, spectators left out.</summary>
    private IEnumerable<Network.BedrockConnection> PlayersNear(World world, int x, int y, int z, double range) =>
        _players.Where(p => p.IsInGame && !p.Dead && p.World == world && p.GameMode != GameMode.Spectator
            && Math.Pow(p.Position.X - x - 0.5, 2) + Math.Pow(p.Position.Y - Network.BedrockConnection.EyeHeight - y - 0.5, 2)
            + Math.Pow(p.Position.Z - z - 0.5, 2) <= range * range);

    /// <summary>Gives a spawner its mob (spawn egg); false when it has that one already or is not a spawner.</summary>
    public bool SetSpawner(World world, int x, int y, int z, MobKind kind)
    {
        if (world.GetBlock(x, y, z)?.Name == "minecraft:trial_spawner")
            return SetTrialSpawner(world, x, y, z, kind);
        if (world.GetBlock(x, y, z)?.Name != "minecraft:mob_spawner")
            return false;
        var entity = world.GetBlockEntity(x, y, z) ?? new BlockEntity("MobSpawner", 0); // none in worlds saved before
        if (entity.Data.GetValueOrDefault("EntityIdentifier") as string == kind.Id)
            return false;
        entity.Data["EntityIdentifier"] = kind.Id;
        entity.Data["DisplayEntityWidth"] = kind.Width;
        entity.Data["DisplayEntityHeight"] = kind.Height;
        entity.Data["DisplayEntityScale"] = 1f;
        entity.Data["Delay"] = entity.Data["MinSpawnDelay"] = (short)200;
        entity.Data["MaxSpawnDelay"] = (short)799;
        entity.Data["SpawnCount"] = entity.Data["SpawnRange"] = (short)4;
        entity.Data["MaxNearbyEntities"] = (short)6;
        entity.Data["RequiredPlayerRange"] = (short)16;
        entity.CookTicks = Random.Shared.Next(200, 800);
        world.SetBlockEntity(x, y, z, entity);
        BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
        return true;
    }
}
