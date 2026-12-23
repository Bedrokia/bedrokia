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

using System.Text.Json;
using Bedrokia.Protocol;
using Bedrokia.Server.Core;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;

namespace Bedrokia.Server
{
    // Trial spawners and vaults. Rules from minecraft.wiki, loot in Data/loot.tsv; NBT names and types as Geyser (MIT) sends them,
    // translator/level/block/entity/TrialSpawnerBlockEntityTranslator.java and VaultBlockEntityTranslator.java.
    public sealed partial class BedrokiaServer
    {
        // trial_spawner_state
        private const int TrialWaiting = 1, TrialActive = 2, TrialWon = 3, TrialEjecting = 4, TrialCooldown = 5;
        private const int TrialCooldownSeconds = 30 * 60;
        private const int VaultMemory = 128; // players a vault remembers

        internal sealed class Trial
        {
            public readonly HashSet<string> Players = [];
            public readonly List<Mob> Mobs = [];
            public int Spawned;
            public long NextSpawn;
        }

        private bool SetTrialSpawner(World world, int x, int y, int z, MobKind kind)
        {
            var entity = world.GetBlockEntity(x, y, z) ?? new BlockEntity("TrialSpawner", 0);
            if (TrialKind(entity) == kind)
                return false;
            entity.Data["spawn_data"] = new OrderedDictionary<string, object> { ["TypeId"] = kind.Id, ["Weight"] = 1 };
            entity.Trial = null;
            world.SetBlockEntity(x, y, z, entity);
            BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
            return true;
        }

        private static MobKind? TrialKind(BlockEntity entity) =>
            MobManager.KindOf((entity.Data.GetValueOrDefault("spawn_data") as OrderedDictionary<string, object>)?.GetValueOrDefault("TypeId") as string);

        private void TickTrialSpawner(World world, int x, int y, int z, BlockEntity entity)
        {
            if (world.GetBlock(x, y, z) is not { } block || TrialKind(entity) is not { } kind)
                return;
            var state = Convert.ToInt32(block.States.GetValueOrDefault("trial_spawner_state", 0));
            var ominous = Convert.ToInt32(block.States.GetValueOrDefault("ominous", (byte)0)) != 0;
            switch (state)
            {
                case TrialCooldown:
                    if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Convert.ToInt64(entity.Data.GetValueOrDefault("_until", 0L)))
                        SetState(TrialWaiting);
                    return;
                case TrialWon:
                    if ((entity.CookTicks -= SpawnerStep) <= 0)
                        SetState(TrialEjecting);
                    return;
                case TrialEjecting:
                    if ((entity.CookTicks -= SpawnerStep) > 0)
                        return;
                    entity.CookTicks = 30;
                    if (EjectNext(world, x, y, z, entity, "trial_spawner.eject_item"))
                        return;
                    PlaySound("trial_spawner.close_shutter", x + 0.5, y + 0.5, z + 0.5, world);
                    entity.Data["_until"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + TrialCooldownSeconds;
                    SetState(TrialCooldown);
                    return;
            }

            var near = PlayersNear(world, x, y, z, 14).Where(p => p.GameMode != GameMode.Creative).ToList();
            if (entity.Trial is not { } trial)
            {
                if (near.Count == 0 || kind.Hostile && (!Config.SpawnMonsters || Config.Difficulty == Difficulty.Peaceful))
                {
                    if (state != TrialWaiting)
                        SetState(TrialWaiting);
                    return;
                }
                entity.Trial = trial = new Trial { NextSpawn = CurrentTick + 40 };
                PlaySound("trial_spawner.detect_player", x + 0.5, y + 0.5, z + 0.5, world);
                SetState(TrialActive);
            }
            foreach (var player in near)
                trial.Players.Add(MobManager.OwnerKey(player));
            trial.Mobs.RemoveAll(m => m.Dead || !Mobs.All.Contains(m));
            // Six mobs, two at a time; two and one more for each player after the first.
            var others = trial.Players.Count - 1;
            if (trial.Spawned >= 6 + 2 * others)
            {
                if (trial.Mobs.Count > 0)
                    return;
                var table = (ominous ? "spawners_ominous_" : "spawners_") + (Random.Shared.Next(2) == 0 ? "key" : "consumables");
                SetLoot(entity, [.. trial.Players.SelectMany(_ => Loot.Roll(table, Random.Shared))]);
                entity.Trial = null;
                entity.CookTicks = 40;
                PlaySound("trial_spawner.open_shutter", x + 0.5, y + 0.5, z + 0.5, world);
                SetState(TrialWon);
                return;
            }
            if (near.Count == 0 || trial.Mobs.Count >= 2 + others || CurrentTick < trial.NextSpawn)
                return;
            trial.NextSpawn = CurrentTick + 20;
            if (Mobs.SpawnTrialMob(world, x, y, z, kind) is not { } mob)
                return;
            trial.Mobs.Add(mob);
            trial.Spawned++;
            PlaySound("trial_spawner.spawn_mob", mob.X, mob.Y, mob.Z, world);

            void SetState(int value) => ChangeState(world, x, y, z, "trial_spawner_state", value);
        }

        private void TickVault(World world, int x, int y, int z, BlockEntity entity)
        {
            if (world.GetBlock(x, y, z) is not { } block)
                return;
            switch (block.States.GetValueOrDefault("vault_state") as string)
            {
                case "unlocking":
                    if ((entity.CookTicks -= SpawnerStep) > 0)
                        return;
                    PlaySound("vault.open_shutter", x + 0.5, y + 0.5, z + 0.5, world);
                    ChangeState(world, x, y, z, "vault_state", "ejecting");
                    return;
                case "ejecting":
                    if ((entity.CookTicks -= SpawnerStep) > 0)
                        return;
                    entity.CookTicks = 20;
                    if (EjectNext(world, x, y, z, entity, "vault.eject_item"))
                        return;
                    PlaySound("vault.close_shutter", x + 0.5, y + 0.5, z + 0.5, world);
                    ChangeState(world, x, y, z, "vault_state", "inactive");
                    return;
                case var state:
                    var active = state == "active";
                    var opened = Opened(entity);
                    var near = PlayersNear(world, x, y, z, active ? 4.5 : 4).Where(p => !opened.Contains(MobManager.OwnerKey(p))).ToList();
                    if (active != near.Count > 0)
                    {
                        PlaySound(active ? "vault.deactivate" : "vault.activate", x + 0.5, y + 0.5, z + 0.5, world);
                        ChangeState(world, x, y, z, "vault_state", active ? "inactive" : "active");
                    }
                    else if (!active || (entity.CookTicks -= SpawnerStep) > 0)
                        return;
                    entity.CookTicks = 20;
                    ShowVault(world, x, y, z, entity, near.Count > 0 ? Loot.Roll(VaultTable(block), Random.Shared).FirstOrDefault() : null, near);
                    return;
            }
        }

        private static string VaultTable(BlockType vault) =>
            Convert.ToInt32(vault.States.GetValueOrDefault("ominous", (byte)0)) != 0 ? "vault_reward_ominous" : "vault_reward";

        // The item that turns inside, and the players it draws particles to.
        private void ShowVault(World world, int x, int y, int z, BlockEntity entity, ItemStack? shown, List<Network.BedrockConnection> players)
        {
            var item = new OrderedDictionary<string, object>
            {
                ["Count"] = (byte)(shown?.Count ?? 0), ["Damage"] = (short)(shown?.Meta ?? 0), ["Name"] = shown?.Type.Name ?? "",
            };
            if (shown?.Nbt is { } tag)
                item["tag"] = tag;
            entity.Data["display_item"] = item;
            entity.Data["connected_players"] = new NbtList(4, [.. players.Select(p => (object)p.EntityId)]); // 4: long tag
            entity.Data["connected_particle_range"] = 4.5f;
            BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
        }

        private static string[] Opened(BlockEntity vault) => (vault.Data.GetValueOrDefault("_opened") as string)?.Split('\n') ?? [];

        /// <summary>A player puts a key in a vault: true when it takes it (once per player).</summary>
        internal bool UnlockVault(Network.BedrockConnection player, BlockType block, int x, int y, int z)
        {
            var world = player.World;
            var entity = world.GetBlockEntity(x, y, z) ?? new BlockEntity("Vault", 0);
            var table = VaultTable(block);
            var opened = Opened(entity);
            var key = MobManager.OwnerKey(player);
            var rightKey = player.Inventory.Held?.Type.Name == (table == "vault_reward" ? "minecraft:trial_key" : "minecraft:ominous_trial_key");
            if (block.States.GetValueOrDefault("vault_state") as string is "unlocking" or "ejecting")
                return false;
            if (!rightKey || opened.Contains(key))
            {
                PlaySound(rightKey ? "vault.reject_rewarded_player" : "vault.insert_item_fail", x + 0.5, y + 0.5, z + 0.5, world);
                return false;
            }
            var loot = Loot.Roll(table, Random.Shared);
            if (loot.Count == 0)
                return false;
            SetLoot(entity, loot);
            entity.Data["_opened"] = string.Join('\n', opened.Append(key).TakeLast(VaultMemory));
            entity.CookTicks = 20;
            world.SetBlockEntity(x, y, z, entity);
            PlaySound("vault.insert_item", x + 0.5, y + 0.5, z + 0.5, world);
            ChangeState(world, x, y, z, "vault_state", "unlocking");
            ShowVault(world, x, y, z, entity, loot[0], []);
            return true;
        }

        // What is left to eject is saved with the block: a restart loses nothing.
        private static void SetLoot(BlockEntity entity, List<ItemStack> loot) =>
            entity.Data["_loot"] = JsonSerializer.Serialize(loot.Select(Mob.SaveStack));

        private bool EjectNext(World world, int x, int y, int z, BlockEntity entity, string sound)
        {
            var left = entity.Data.GetValueOrDefault("_loot") is string json ? JsonSerializer.Deserialize<List<List<PlayerData.SavedStack>>>(json)! : [];
            if (left.Count == 0)
                return false;
            var stack = Mob.LoadStack(left[0]);
            left.RemoveAt(0);
            entity.Data["_loot"] = JsonSerializer.Serialize(left);
            world.LoadedChunk(x >> 4, z >> 4)!.Dirty = true;
            if (stack is not null)
                DropItem(stack, x + 0.5f, y + 1.2f, z + 0.5f, world: world);
            PlaySound(sound, x + 0.5, y + 1, z + 0.5, world);
            return true;
        }

        private void ChangeState(World world, int x, int y, int z, string key, object value)
        {
            if (world.GetBlock(x, y, z)?.WithState(key, value) is { } block && world.SetBlock(x, y, z, block))
                BroadcastIn(world, Packets.UpdateBlock(x, y, z, block.NetworkId));
        }
    }
}

namespace Bedrokia.Server.Network
{
    public sealed partial class BedrockConnection
    {
        private bool UseVault(BlockType block, int x, int y, int z)
        {
            if (block.Name != "minecraft:vault" || Inventory.Held is null)
                return false;
            if (_server.UnlockVault(this, block, x, y, z) && GameMode != GameMode.Creative)
                Send(Inventory.ConsumeHeld());
            return true;
        }
    }
}
