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
using Bedrokia.Server.Network;

namespace Bedrokia.Server;

/// <summary>Brittle ice that cracks under who stands on it, and the push of the potent sulfur geysers. Rules from the Minecraft wiki.</summary>
public sealed partial class BedrokiaServer
{
    // --- Brittle ice ---

    private const int CrackTicks = 24;

    // The brittle ice stood on: when it cracks next, and when someone was last seen on it.
    private readonly Dictionary<(World World, int X, int Y, int Z), (long Next, long Seen)> _stoodOn = [];

    // One block is read under each player and mob on the ground, every other tick (nobody crosses a block faster).
    // ponytail: only the block under the middle of the body counts, not the others its feet touch.
    private void TickBrittleIce()
    {
        if (CurrentTick % 2 != 0)
            return;
        foreach (var player in _players)
            if (player.IsInGame && !player.Dead && player.GameMode != GameMode.Spectator && player.Riding is null)
                StandOn(player.World, player.Position.X, player.Position.Y - BedrockConnection.EyeHeight, player.Position.Z, player);
        for (var i = 0; i < Mobs.All.Count; i++)
            if (Mobs.All[i] is { Dead: false, OnGround: true, World: { } world } mob && mob.Kind != MobKind.Frostbite && mob.Kind != MobKind.Stray)
                StandOn(world, mob.X, mob.Y, mob.Z, null);
        if (_stoodOn.Count == 0)
            return;
        foreach (var (at, (_, seen)) in _stoodOn.ToArray())
            if (seen != CurrentTick)
                _stoodOn.Remove(at);
    }

    private void StandOn(World world, double px, double feet, double pz, BedrockConnection? player)
    {
        int x = (int)Math.Floor(px), y = (int)Math.Floor(feet - 0.05), z = (int)Math.Floor(pz);
        if (world.GetBlock(x, y, z) is not { } ground || ground.IsAir)
            return;
        // Through a carpet or a layer of snow, when the feet are on it and not in the air above.
        if (ground.Name == "minecraft:snow_layer" || ground.Name.EndsWith("carpet"))
        {
            if (feet > y + BlockPhysics.Boxes(ground).Select(b => b[4]).DefaultIfEmpty(0).Max() + 0.05)
                return;
            ground = world.GetBlock(x, --y, z);
        }
        if (ground?.Name != "minecraft:brittle_ice" || player?.SpawnProtected(x, z) == true)
            return;
        var at = (world, x, y, z);
        var known = _stoodOn.TryGetValue(at, out var stood);
        var cracks = !known || CurrentTick >= stood.Next;
        _stoodOn[at] = (cracks ? CurrentTick + CrackTicks : stood.Next, CurrentTick);
        if (cracks)
            Crack(world, x, y, z);
    }

    // One stage further; past the last one it breaks, and the brittle ice around cracks in turn.
    private void Crack(World world, int x, int y, int z)
    {
        if (world.GetBlock(x, y, z) is not { Name: "minecraft:brittle_ice" } ice)
            return;
        if (State(ice, "age") is < 3 and var age)
        {
            if (Form(world, x, y, z, ice.WithState("age", age + 1)))
                SoundAt(world, x, y, z, "block.brittle_ice.crack", 0.3f);
            return;
        }
        if (!Form(world, x, y, z, Blocks.Air))
            return;
        SoundAt(world, x, y, z, "block.brittle_ice.break", 0.8f);
        BroadcastIn(world, Packets.LevelEvent(2001, x, y, z, unchecked((int)ice.NetworkId))); // break particles
        for (var face = 0; face < 6; face++)
        {
            var (dx, dy, dz) = BedrockConnection.FaceOffset(face);
            if (world.GetBlock(x + dx, y + dy, z + dz)?.Name == "minecraft:brittle_ice")
                Schedule(1, () => Crack(world, x + dx, y + dy, z + dz)); // a tick later: a whole lake may follow
        }
    }

    // --- Geysers of potent sulfur ---

    private readonly List<(World World, int X, int Y, int Z, int Depth)> _geysers = [];

    // Height of the players a geyser carries when last looked at: one still rising is left alone, free to steer out.
    private readonly Dictionary<BedrockConnection, float> _carried = [];

    // Called every second while it erupts.
    private void Erupt(World world, int x, int y, int z, int depth, string state, bool starts)
    {
        if (!_players.Any(p => p.IsInGame && p.World == world && Math.Abs(p.Position.X - x) < 64 && Math.Abs(p.Position.Z - z) < 64))
            return;
        _geysers.Add((world, x, y, z, depth));
        var sound = state == "continuous" ? "block.potent_sulfur.geyser_continuous_eruption_" : "block.potent_sulfur.geyser_eruption_";
        SoundAt(world, x, y, z, sound + (starts ? "start" : "active"), starts ? 1 : 2);
    }

    /// <summary>The upward speed that carries a body <paramref name="height"/> blocks high: its flight played backwards from the top.</summary>
    // ponytail: the push of the game is not documented; this one just reaches the documented height.
    internal static double LaunchSpeed(double height, double gravity = 0.08)
    {
        double speed = 0;
        for (var risen = 0.0; risen < height; risen += speed)
            speed = speed / 0.98 + gravity;
        return speed;
    }

    private void TickGeysers()
    {
        if (_geysers.Count == 0)
        {
            _carried.Clear();
            return;
        }
        if (CurrentTick % 2 != 0)
            return;
        foreach (var (world, x, y, z, depth) in _geysers)
        {
            if (world.GetBlock(x, y, z) is not { Name: "minecraft:potent_sulfur" })
                continue; // broken since
            int surface = y + 1 + depth, top = surface;
            while (top < surface + 5 * depth && world.GetBlock(x, top, z) is { } block && !BlockPhysics.IsSolid(block))
                top++;
            bool Inside(double px, double feet, double pz) => px >= x && px < x + 1 && pz >= z && pz < z + 1 && feet >= y + 0.9 && feet < top;

            foreach (var player in _players)
            {
                if (!player.IsInGame || player.Dead || player.World != world || player.GameMode == GameMode.Spectator || player.IsFlying || player.Riding is not null)
                    continue;
                var (px, eyes, pz) = player.Position;
                var feet = eyes - BedrockConnection.EyeHeight;
                if (!Inside(px, feet, pz))
                    continue;
                if (feet < surface || !_carried.TryGetValue(player, out var before) || feet <= before) // water slows it: pushed all the way
                    player.Launch(LaunchSpeed(top - feet));
                _carried[player] = feet;
            }
            foreach (var mob in Mobs.All)
                if (!mob.Dead && mob.World == world && mob.Rider is null && Inside(mob.X, mob.Y, mob.Z))
                    (mob.Vy, mob.OnGround, mob.FallDistance) = (Math.Max(mob.Vy, LaunchSpeed(top - mob.Y)), false, 0);
            foreach (var item in world.DroppedItems.InChunk(x >> 4, z >> 4) ?? [])
                if (Inside(item.X, item.Y, item.Z))
                    item.Vy = Math.Max(item.Vy, (float)LaunchSpeed(top - item.Y, 0.04));
        }
    }
}
