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

using Bedrokia.Server.Game;

namespace Bedrokia.Server.Entities;

/// <summary>
/// Falling sand and gravel: the block becomes a "minecraft:falling_block" entity that clients animate, then lands
/// on the first solid block (or drops as an item if its landing spot is taken). Physics from vanilla (gravity 0.04,
/// drag 0.98 per tick). Game thread only.
/// </summary>
public sealed class FallingBlocks(BedrokiaServer server, World world)
{
    private sealed class Falling(long entityId, int x, double y, int z, BlockType block)
    {
        public long EntityId { get; } = entityId;
        public int X { get; } = x;
        public int Z { get; } = z;
        public double Y = y;
        public double StartY { get; } = y;
        public double Vy;
        public BlockType Block { get; } = block;
        public int Ticks;
    }

    /// <summary>Height clients add to a falling block's position (Dragonfly fallingBlockType.NetworkOffset).</summary>
    private const double NetworkOffset = 0.49;

    /// <summary>Ticks clients take to glide to the last position they were sent.</summary>
    private const int GlideTicks = 2;

    private readonly List<Falling> _falling = [];
    private readonly List<(long EntityId, int X, int Y, int Z, int Ticks)> _arriving = []; // landed, but still gliding down on the clients

    /// <summary>Number of falling blocks currently active in the world.</summary>
    public int Count => _falling.Count;

    internal IEnumerable<long> Ids => _falling.Select(f => f.EntityId).Concat(_arriving.Select(a => a.EntityId));

    public void Spawn(int x, int y, int z, BlockType block)
    {
        if (server.Events.HasBlockFall)
        {
            var fallEv = new BlockFallEvent(new BlockPos(x, y, z), (uint)block.NetworkId);
            if (!server.Events.OnBlockFall(fallEv))
                return;
        }

        var falling = new Falling(server.NextEntityId(), x, y, z, block);
        _falling.Add(falling);
        server.BroadcastIn(world, EntityPackets.AddActor(falling.EntityId, "minecraft:falling_block", x + 0.5, y + NetworkOffset, z + 0.5, 0, 1, 1, 0,
            0.98f, 0.98f, EntityPackets.FlagHasCollision, // no gravity: the client would add its own fall to the positions sent
             variant: unchecked((int)block.NetworkId)));
    }

    public void Tick()
    {
        for (var i = _arriving.Count - 1; i >= 0; i--)
        {
            var (id, ax, ay, az, ticks) = _arriving[i];
            if (ticks > 1)
            {
                _arriving[i] = (id, ax, ay, az, ticks - 1);
                continue;
            }
            _arriving.RemoveAt(i);
            if (world.GetBlock(ax, ay, az) is { } now) // the block as it is by now
                server.BroadcastIn(world, Bedrokia.Protocol.Packets.UpdateBlock(ax, ay, az, now.NetworkId));
            server.BroadcastIn(world, Bedrokia.Protocol.Packets.RemoveActor(id));
        }

        // The lowest of a column first, so that the others land on it; those a landing makes fall wait for the next tick.
        foreach (var falling in _falling.OrderBy(f => f.Y).ToList())
        {
            falling.Ticks++;
            falling.Vy = falling.Vy * 0.98 - 0.04; // drag before gravity, as Dragonfly
            var next = falling.Y + falling.Vy;
            // Every block on the way: a long fall goes through more than one per tick.
            var (floor, lowest) = ((int)Math.Floor(falling.Y), (int)Math.Floor(next));
            while (floor > lowest && !BlockPhysics.IsSolid(world.GetBlock(falling.X, floor, falling.Z)))
                floor--;
            var landed = BlockPhysics.IsSolid(world.GetBlock(falling.X, floor, falling.Z));
            if (!landed && falling.Ticks < 600 && next > Chunk.MinY)
            {
                falling.Y = next;
                server.BroadcastIn(world, EntityPackets.MoveAbsolute(falling.EntityId, falling.X + 0.5, falling.Y + NetworkOffset, falling.Z + 0.5, 0, 0, false));
                continue;
            }
            _falling.Remove(falling);
            var landY = floor + 1;
            server.BroadcastIn(world, EntityPackets.MoveAbsolute(falling.EntityId, falling.X + 0.5, landY + NetworkOffset, falling.Z + 0.5, 0, 0, true));
            _arriving.Add((falling.EntityId, falling.X, landY, falling.Z, GlideTicks));
            var target = world.GetBlock(falling.X, landY, falling.Z);
            var landBlockId = (uint)falling.Block.NetworkId;
            var blockToPlace = falling.Block;
            bool dropAsItem = false;

            if (server.Events.HasBlockLand)
            {
                var landEv = new BlockLandEvent((ulong)falling.EntityId, new BlockPos(falling.X, landY, falling.Z), landBlockId);
                if (!server.Events.OnBlockLand(landEv))
                {
                    // Si annulé -> drop en DroppedItem
                    dropAsItem = true;
                }
                else if (landEv.BlockId != landBlockId)
                {
                    blockToPlace = Blocks.ById(unchecked((ushort)landEv.BlockId)) ?? falling.Block;
                }
            }

            var isAnvil = Anvil.IsAnvilBlock(falling.Block.Name);
            if (isAnvil)
            {
                var fallDistance = (float)Math.Max(0, falling.StartY - landY);
                if (fallDistance > 1)
                {
                    var impactDamage = Math.Min(40f, (fallDistance - 1) * 2f);
                    foreach (var player in server.Players.Where(p => p.World == world && !p.Dead))
                    {
                        if (Math.Abs(player.Position.X - (falling.X + 0.5f)) < 0.8f &&
                            Math.Abs(player.Position.Z - (falling.Z + 0.5f)) < 0.8f &&
                            Math.Abs(player.Position.Y - landY) < 1.5f)
                        {
                            player.Damage(impactDamage, falling.X + 0.5, falling.Z + 0.5, armour: true, source: DamageSource.Custom());
                        }
                    }
                    foreach (var mob in server.Mobs.All.Where(m => !m.Dead && world == server.World))
                    {
                        if (Math.Abs(mob.X - (falling.X + 0.5f)) < 0.8f &&
                            Math.Abs(mob.Z - (falling.Z + 0.5f)) < 0.8f &&
                            Math.Abs(mob.Y - landY) < 1.5f)
                        {
                            server.Mobs.Damage(mob, impactDamage, (falling.X + 0.5, falling.Z + 0.5));
                        }
                    }
                }

                var degradeChance = 0.05 + fallDistance * 0.05;
                if (Random.Shared.NextDouble() < degradeChance)
                {
                    if (Anvil.NextDamageState(blockToPlace) is { } degraded)
                        blockToPlace = degraded;
                }

                if (blockToPlace.IsAir)
                    server.PlaySound("random.anvil_break", falling.X + 0.5, landY, falling.Z + 0.5, world);
                else
                    server.PlaySound("random.anvil_land", falling.X + 0.5, landY, falling.Z + 0.5, world);
            }

            blockToPlace = server.Landed(world, falling.X, landY, falling.Z, blockToPlace, target);
            if (!dropAsItem && target is not null && !BlockPhysics.IsSolid(target) && !blockToPlace.IsAir)
            {
                world.SetBlock(falling.X, landY, falling.Z, blockToPlace);
                server.NeighboursChanged(world, falling.X, landY, falling.Z);
            }
            else if (ItemStack.Of(falling.Block.Name) is { } item && !blockToPlace.IsAir)
                server.DropItem(item, falling.X + 0.5f, landY + 0.5f, falling.Z + 0.5f, world: world);
        }

    }
}
