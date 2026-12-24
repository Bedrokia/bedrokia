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

using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;

namespace Bedrokia.Server
{
    // Golems built from blocks, and the statue a copper golem becomes. Shapes from minecraft.wiki.
    public sealed partial class BedrokiaServer
    {
        internal static readonly string[] CopperStages = ["", "exposed_", "weathered_", "oxidized_"];

        /// <summary>
        /// A carved or lit pumpkin came at (x, y, z), the last block of a golem: two snow blocks, a T of iron or one block
        /// of copper, in any direction. The blocks stay when the golem may not spawn (mobs off, refused by a plugin).
        /// </summary>
        public bool TryBuildGolem(World world, int x, int y, int z)
        {
            if (world.GetBlock(x, y, z) is not { Name: "minecraft:carved_pumpkin" or "minecraft:lit_pumpkin" } head)
                return false;
            foreach (var (dx, dy, dz) in new[] { (0, -1, 0), (0, 1, 0), (1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1) })
            {
                var body = At(dx, dy, dz);
                if (body == "snow" && At(2 * dx, 2 * dy, 2 * dz) == "snow")
                    return Build(MobKind.SnowGolem, (0, 0, 0), (dx, dy, dz), (2 * dx, 2 * dy, 2 * dz)) is not null;
                if (body == "iron_block" && At(2 * dx, 2 * dy, 2 * dz) == "iron_block")
                    foreach (var (ax, ay, az) in new[] { (1, 0, 0), (0, 0, 1), (0, 1, 0) })
                        if (dx * ax + dy * ay + dz * az == 0 && At(dx + ax, dy + ay, dz + az) == "iron_block" && At(dx - ax, dy - ay, dz - az) == "iron_block"
                            && At(ax, ay, az) == "air" && At(-ax, -ay, -az) == "air"
                            && At(2 * dx + ax, 2 * dy + ay, 2 * dz + az) == "air" && At(2 * dx - ax, 2 * dy - ay, 2 * dz - az) == "air")
                            return Build(MobKind.IronGolem, (0, 0, 0), (dx, dy, dz), (2 * dx, 2 * dy, 2 * dz), (dx + ax, dy + ay, dz + az), (dx - ax, dy - ay, dz - az)) is not null;
                var copper = body.StartsWith("waxed_") ? body[6..] : body;
                var stage = copper == "copper_block" ? 0 : Array.FindIndex(CopperStages, 1, s => copper == s + "copper");
                if (stage < 0 || Build(MobKind.CopperGolem, (0, 0, 0)) is not { } golem)
                    continue;
                golem.State.Oxidation = stage;
                PlaySound("mob.copper_golem.spawn", golem.X, golem.Y, golem.Z, world);
                var chest = Blocks.Get(CopperStages[stage] + "copper_chest",
                    ("minecraft:cardinal_direction", head.States.GetValueOrDefault("minecraft:cardinal_direction", "south")));
                SetBlockAndUpdate(x + dx, y + dy, z + dz, chest, world);
                if (BlockEntity.For(chest) is { } entity)
                {
                    world.SetBlockEntity(x + dx, y + dy, z + dz, entity);
                    BroadcastIn(world, BlockEntity.DataPacket(x + dx, y + dy, z + dz, entity));
                    world.PairChest(x + dx, y + dy, z + dz);
                }
                return true;
            }
            return false;

            string At(int ox, int oy, int oz) => world.GetBlock(x + ox, y + oy, z + oz)?.Name["minecraft:".Length..] ?? "";

            Mob? Build(MobKind kind, params (int X, int Y, int Z)[] parts)
            {
                var foot = parts.MinBy(p => p.Y);
                if (Mobs.Spawn(kind, x + foot.X + 0.5, y + foot.Y, z + foot.Z + 0.5, world) is not { } golem)
                    return null;
                foreach (var (px, py, pz) in parts)
                    SetBlockAndUpdate(x + px, y + py, z + pz, Blocks.Air, world);
                return golem;
            }
        }
    }
}

namespace Bedrokia.Server.Network
{
    public sealed partial class BedrockConnection
    {
        // An empty hand changes the pose of a copper golem statue.
        private bool PoseStatue(BlockType block, int x, int y, int z)
        {
            if (Inventory.Held is not null || !block.Name.EndsWith("copper_golem_statue") || SpawnProtected(x, z))
                return false;
            var entity = World.GetBlockEntity(x, y, z) ?? BlockEntity.For(block)!;
            entity.Data["Pose"] = (Convert.ToInt32(entity.Data.GetValueOrDefault("Pose", 0)) + 1) % 4;
            World.SetBlockEntity(x, y, z, entity);
            _server.BroadcastIn(World, BlockEntity.DataPacket(x, y, z, entity));
            return true;
        }

        // An axe takes one stage of oxidation off a statue; a clean one comes back to life.
        private bool UseAxeOnStatue(BlockType clicked, int x, int y, int z)
        {
            var name = clicked.Name["minecraft:".Length..];
            if (!clicked.Name.StartsWith("minecraft:") || !name.EndsWith("copper_golem_statue") || SpawnProtected(x, z))
                return false;
            var stage = Array.FindIndex(BedrokiaServer.CopperStages, s => name == s + "copper_golem_statue");
            if (name.StartsWith("waxed_"))
                Turn(name["waxed_".Length..]);
            else if (stage > 0)
                Turn(BedrokiaServer.CopperStages[stage - 1] + "copper_golem_statue");
            else if (_server.Mobs.Spawn(MobKind.CopperGolem, x + 0.5, y, z + 0.5, World) is not null)
                _server.SetBlockAndUpdate(x, y, z, Blocks.Air, World);
            else
                return true;
            _server.PlaySound(name.StartsWith("waxed_") ? "copper.wax.off" : "scrape", x + 0.5, y + 0.5, z + 0.5, World);
            WearHeld(1);
            return true;

            void Turn(string to) => _server.SetBlockAndUpdate(x, y, z, Blocks.Get(to, [.. clicked.States.Select(s => (s.Key, s.Value))]), World);
        }
    }
}
