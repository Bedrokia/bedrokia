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
using Bedrokia.Server.Game;

namespace Bedrokia.Server
{
    public sealed partial class BedrokiaServer
    {
        /// <summary>
        /// A wither skeleton skull was placed at (x, y, z): with two others beside it, on a T of soul sand or soul soil,
        /// the blocks become a wither. They stay when it may not spawn (peaceful, mobs off, refused by a plugin).
        /// </summary>
        internal bool TryBuildWither(World world, int x, int y, int z)
        {
            if (Config.Difficulty == Difficulty.Peaceful)
                return false;
            foreach (var (dx, dz) in new[] { (1, 0), (0, 1) })
                for (var middle = -1; middle <= 1; middle++) // the skull placed is an end or the middle one
                {
                    int cx = x + dx * middle, cz = z + dz * middle;
                    if (!Soul(cx, y - 2, cz) || !Air(cx - dx, cz - dz) || !Air(cx + dx, cz + dz))
                        continue;
                    var parts = new List<(int X, int Y, int Z)> { (cx, y - 2, cz) };
                    for (var i = -1; i <= 1; i++)
                        if (world.GetBlock(cx + dx * i, y, cz + dz * i)?.Name == "minecraft:wither_skeleton_skull" && Soul(cx + dx * i, y - 1, cz + dz * i))
                        {
                            parts.Add((cx + dx * i, y, cz + dz * i));
                            parts.Add((cx + dx * i, y - 1, cz + dz * i));
                        }
                    if (parts.Count < 7)
                        continue;
                    if (Mobs.Spawn(MobKind.Wither, cx + 0.5, y - 2, cz + 0.5, world) is null)
                        return false;
                    foreach (var (px, py, pz) in parts)
                        SetBlockAndUpdate(px, py, pz, Blocks.Air, world);
                    return true;
                }
            return false;

            bool Soul(int bx, int by, int bz) => world.GetBlock(bx, by, bz)?.Name is "minecraft:soul_sand" or "minecraft:soul_soil";
            bool Air(int bx, int bz) => world.GetBlock(bx, y - 2, bz) is { IsAir: true }; // beside the foot of the T
        }
    }
}

namespace Bedrokia.Server.Network
{
    public sealed partial class BedrockConnection
    {
        // An end crystal goes on obsidian or bedrock, whatever the side clicked, with room for it above.
        private bool PlaceEndCrystal(BlockType clicked, int x, int y, int z)
        {
            if (clicked.Name is not ("minecraft:obsidian" or "minecraft:bedrock") || SpawnProtected(x, z)
                || World.GetBlock(x, y + 1, z) is not { IsAir: true }
                || _server.Players.Any(p => p.IsInGame && p.World == World && InTheWay(p.Position.X, p.Position.Y - EyeHeight, p.Position.Z, 0.3, 1.8))
                || _server.Mobs.All.Any(m => m.World == World && !m.Dead && InTheWay(m.X, m.Y, m.Z, m.Width / 2, m.Height))
                || _server.Vehicles.All.Any(v => v.World == World && InTheWay(v.X, v.Y, v.Z, v.Width / 2, v.Height)))
                return false;
            if (_server.Events.HasEntityPlace
                && !_server.Events.OnEntityPlace(new EntityPlaceEvent(this, "minecraft:ender_crystal", new Vector3(x + 0.5f, y + 1, z + 0.5f))))
                return false;
            if (_server.Mobs.Spawn(MobKind.EnderCrystal, x + 0.5, y + 1, z + 0.5, World) is null)
                return false;
            if (GameMode != GameMode.Creative)
                Send(Inventory.ConsumeHeld());
            return true;

            // The box of a block, two high, on top of the one clicked.
            bool InTheWay(double ex, double ey, double ez, double half, double height) =>
                ex + half > x && ex - half < x + 1 && ez + half > z && ez - half < z + 1 && ey + height > y + 1 && ey < y + 3;
        }
    }
}
