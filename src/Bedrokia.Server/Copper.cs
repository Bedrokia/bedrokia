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
using Bedrokia.Server.Entities;
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>
/// Copper: it oxidises with time, honeycomb keeps it as it is, an axe or lightning takes the rust off. Rules from the
/// Minecraft wiki and Dragonfly (MIT) block/oxidizable.go. Every state, the contents and the other half are kept.
/// </summary>
public sealed partial class BedrokiaServer
{
    private static readonly string[] OxidationStages = ["", "exposed_", "weathered_", "oxidized_"];

    private static readonly HashSet<string> CopperFamily =
    [
        "copper_block", "cut_copper", "chiseled_copper", "copper_grate", "copper_bulb", "copper_door", "copper_trapdoor", "copper_chest", "copper_bars",
        "copper_chain", "copper_lantern", "copper_golem_statue", "lightning_rod", "cut_copper_stairs", "cut_copper_slab", "double_cut_copper_slab",
    ];

    /// <summary>Family, stage (0 to 3) and wax of a copper block; null for any other block.</summary>
    internal static (string Family, int Stage, bool Waxed)? CopperOf(string name)
    {
        if (!name.Contains("copper") && !name.Contains("lightning_rod"))
            return null;
        var waxed = name.StartsWith("waxed_");
        if (waxed)
            name = name["waxed_".Length..];
        var stage = Array.FindIndex(OxidationStages, 1, name.StartsWith);
        if (stage < 0)
            stage = 0;
        name = name[OxidationStages[stage].Length..];
        if (name == "copper")
            name = "copper_block";
        return CopperFamily.Contains(name) ? (name, stage, waxed) : null;
    }

    // Only plain copper is called "copper_block", the others are "exposed_copper", "waxed_copper"...
    internal static string CopperName(string family, int stage, bool waxed) =>
        (waxed ? "waxed_" : "") + OxidationStages[stage] + (family == "copper_block" && (stage > 0 || waxed) ? "copper" : family);

    /// <summary>The sound of a note block on plain, cut or chiseled copper; null on any other block, bulbs, grates and doors included.</summary>
    internal static string? Trumpet(BlockType? below) => below is not null && CopperOf(Short(below)) is { } copper
        && (copper.Family is "copper_block" or "chiseled_copper" || copper.Family.Contains("cut_copper"))
        ? "note.trumpet" + new[] { "", "_exposed", "_weathered", "_oxidized" }[copper.Stage] : null;

    private static bool Oxidises(string name) => CopperOf(name) is { Waxed: false, Stage: < 3 };

    private void Oxidise(World world, int x, int y, int z, BlockType block)
    {
        if (_blockRandom.Next(1125) >= 64 || CopperOf(Short(block)) is not { } copper)
            return;
        int same = 0, older = 0;
        for (var dx = -4; dx <= 4; dx++)
        for (var dy = -4 + Math.Abs(dx); dy <= 4 - Math.Abs(dx); dy++)
        {
            var rest = 4 - Math.Abs(dx) - Math.Abs(dy);
            for (var dz = -rest; dz <= rest; dz++)
            {
                if ((dx, dy, dz) == (0, 0, 0) || CopperOf(Short(world.GetBlock(x + dx, y + dy, z + dz))) is not { Waxed: false } near)
                    continue;
                if (near.Stage < copper.Stage)
                    return; // the youngest around goes first
                if (near.Stage > copper.Stage)
                    older++;
                else
                    same++;
            }
        }
        var share = (older + 1.0) / (older + same + 1);
        if (_blockRandom.NextDouble() < share * share * (copper.Stage == 0 ? 0.75 : 1))
            ChangeCopper(world, x, y, z, copper.Stage + 1, waxed: false);
    }

    /// <summary>Gives a copper block another stage or wax, with its other half (door, double chest); false when it is no copper or a plugin refuses.</summary>
    internal bool ChangeCopper(World world, int x, int y, int z, int stage, bool waxed)
    {
        if (world.GetBlock(x, y, z) is not { } block || CopperOf(Short(block)) is not { } copper)
            return false;
        var changed = Renamed(block, CopperName(copper.Family, stage, waxed));
        if (Events.HasBlockForm)
        {
            var ev = new BlockFormEvent(new BlockPos(x, y, z), block.NetworkId, changed.NetworkId);
            if (!Events.OnBlockForm(ev))
                return false;
        }
        var pair = world.GetBlockEntity(x, y, z) is { } chest ? World.PairOf(chest, y) : null;
        SetCopper(world, x, y, z, changed);
        if ((copper.Family == "copper_door" ? BlockPlacement.OtherHalf(block, x, y, z) : pair) is { } other
            && world.GetBlock(other.X, other.Y, other.Z) is { } half && CopperOf(Short(half))?.Family == copper.Family)
            SetCopper(world, other.X, other.Y, other.Z, Renamed(half, changed.Name));
        return true;
    }

    private void SetCopper(World world, int x, int y, int z, BlockType block)
    {
        var entity = world.GetBlockEntity(x, y, z);
        if (!world.SetBlock(x, y, z, block))
            return;
        BroadcastIn(world, Packets.UpdateBlock(x, y, z, block.NetworkId));
        if (entity is null)
            return;
        if (world.GetBlockEntity(x, y, z) is null)
            world.SetBlockEntity(x, y, z, entity);
        BroadcastIn(world, BlockEntity.DataPacket(x, y, z, entity));
    }

    // --- Lightning ---

    // A strike goes to a rod in the 16 blocks around. ponytail: 128 in vanilla, too many blocks to look at without an index.
    private static (int X, int Y, int Z)? NearestRod(World world, double x, double y, double z)
    {
        int bx = (int)Math.Floor(x), by = (int)Math.Floor(y), bz = (int)Math.Floor(z);
        (int, int, int)? found = null;
        var nearest = int.MaxValue;
        for (var dx = -16; dx <= 16; dx++)
        for (var dz = -16; dz <= 16; dz++)
        for (var dy = -16; dy <= 16; dy++)
            if (dx * dx + dy * dy + dz * dz is var d && d < nearest && world.GetBlock(bx + dx, by + dy, bz + dz) is { } block && block.Name.EndsWith("lightning_rod"))
                (nearest, found) = (d, (bx + dx, by + dy, bz + dz));
        return found;
    }

    /// <summary>Lightning struck the block at (x, y, z): a rod gives a pulse, and copper there and around loses its rust.</summary>
    private void StruckByLightning(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is { } rod && rod.Name.EndsWith("lightning_rod"))
        {
            SetBlockAndUpdate(x, y, z, rod.WithState("powered_bit", 1), world);
            var (rx, ry, rz) = (x, y, z);
            Schedule(8, () =>
            {
                if (world.GetBlock(rx, ry, rz) is { } now && now.Name.EndsWith("lightning_rod"))
                    SetBlockAndUpdate(rx, ry, rz, now.WithState("powered_bit", 0), world);
            });
            var (dx, dy, dz) = BedrockConnection.FaceOffset(State(rod, "facing_direction") ^ 1);
            (x, y, z) = (x + dx, y + dy, z + dz); // the block it stands on
        }
        if (CopperOf(Short(world.GetBlock(x, y, z))) is not { Waxed: false })
            return;
        ChangeCopper(world, x, y, z, 0, waxed: false);
        for (var walks = 3 + _blockRandom.Next(3); walks > 0; walks--)
        {
            int cx = x, cy = y, cz = z;
            for (var steps = 1 + _blockRandom.Next(8); steps > 0; steps--)
                for (var tries = 0; tries < 10; tries++)
                {
                    int nx = cx + _blockRandom.Next(3) - 1, ny = cy + _blockRandom.Next(3) - 1, nz = cz + _blockRandom.Next(3) - 1;
                    if (CopperOf(Short(world.GetBlock(nx, ny, nz))) is not { Waxed: false } near)
                        continue;
                    if (near.Stage > 0)
                        ChangeCopper(world, nx, ny, nz, near.Stage - 1, waxed: false);
                    (cx, cy, cz) = (nx, ny, nz);
                    break;
                }
        }
    }
}
