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
using Bedrokia.Server.Events;
using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

/// <summary>An armor stand: 0-3 armour (head to feet), 4 main hand, 5 off hand.</summary>
public sealed class ArmorStand(long entityId, World world, double x, double y, double z, float yaw)
{
    public long EntityId { get; } = entityId;
    public World World { get; } = world;
    public double X { get; } = x;
    public double Y { get; internal set; } = y;
    public double Z { get; } = z;
    public float Yaw { get; } = yaw;
    public int Pose { get; internal set; }
    public Inventory Items { get; } = new(6);

    internal long LastHit = -100;
    internal readonly HashSet<BedrockConnection> Viewers = [];
}

/// <summary>
/// Armor stands: placed from their item, dressed and undressed by hand, posed when sneaking, broken with two quick hits.
/// Rules of the Minecraft wiki, size and health of Mojang's samples. Saved with the world (armor_stands.json).
/// </summary>
/// <remarks>ponytail: explosions, fire and pistons do not touch them. Paintings are left out: no source gives the titles the client accepts.</remarks>
public sealed class DecorationManager(BedrokiaServer server)
{
    private const float Width = 0.5f, Height = 1.975f;
    private const int Poses = 13;
    private readonly List<ArmorStand> _stands = [];

    public ArmorStand? Find(long entityId) => _stands.FirstOrDefault(s => s.EntityId == entityId);

    public ArmorStand Place(World world, double x, double y, double z, float yaw)
    {
        var stand = new ArmorStand(server.NextEntityId(), world, x, y, z, yaw);
        _stands.Add(stand);
        server.PlaySound("mob.armor_stand.place", x, y, z, world);
        Sync(stand);
        return stand;
    }

    /// <summary>A click with the held item: posed (sneaking), dressed, or undressed with an empty hand.</summary>
    internal void Use(BedrockConnection player, ArmorStand stand)
    {
        if (player.Inventory.Held is not { } held)
        {
            if (player.Sneaking)
            {
                stand.Pose = (stand.Pose + 1) % Poses;
                Broadcast(stand, EntityPackets.ArmorStandPose(stand.EntityId, stand.Pose));
                return;
            }
            foreach (var slot in new[] { 4, 5, 0, 1, 2, 3 })
                if (stand.Items[slot] is { } worn)
                {
                    stand.Items[slot] = null;
                    player.GiveItem(worn);
                    ShowItems(stand);
                    return;
                }
            return;
        }
        var into = SlotOf(held);
        var before = stand.Items[into];
        stand.Items[into] = held.Split(1);
        if (player.GameMode != GameMode.Creative)
            player.Send(player.Inventory.ConsumeHeld());
        if (before is not null)
            player.GiveItem(before);
        ShowItems(stand);
    }

    private static int SlotOf(ItemStack item)
    {
        var name = item.Type.Name;
        return BedrockConnection.ArmourSlot(name) ?? (name == "minecraft:carved_pumpkin" || name.EndsWith("_skull") || name.EndsWith("_head") ? 0 : name == "minecraft:shield" ? 5 : 4);
    }

    /// <summary>A dispenser puts armour on a stand in front of it; false when none takes it.</summary>
    internal bool Wear(World world, int x, int y, int z, ItemStack item)
    {
        if (SlotOf(item) is not (var slot and < 4))
            return false;
        var stand = _stands.FirstOrDefault(s => s.World == world && (int)Math.Floor(s.X) == x && (int)Math.Floor(s.Z) == z && y >= s.Y - 0.5 && y < s.Y + Height && s.Items[slot] is null);
        if (stand is null)
            return false;
        stand.Items[slot] = item;
        ShowItems(stand);
        return true;
    }

    internal void Hit(BedrockConnection player, ArmorStand stand)
    {
        var quick = server.CurrentTick - stand.LastHit <= 10;
        stand.LastHit = server.CurrentTick;
        if (!quick && player.GameMode != GameMode.Creative)
        {
            server.PlaySound("mob.armor_stand.hit", stand.X, stand.Y, stand.Z, stand.World);
            return;
        }
        if (!_stands.Remove(stand))
            return;
        server.PlaySound("mob.armor_stand.break", stand.X, stand.Y, stand.Z, stand.World);
        Broadcast(stand, Packets.RemoveActor(stand.EntityId));
        for (var slot = 0; slot < stand.Items.Size; slot++)
            Drop(stand.Items[slot]);
        if (player.GameMode != GameMode.Creative)
            Drop(ItemStack.Of("armor_stand"));

        void Drop(ItemStack? item)
        {
            if (item is not null)
                server.DropItem(item, (float)stand.X, (float)stand.Y + 0.5f, (float)stand.Z, world: stand.World);
        }
    }

    public void Tick(long tick)
    {
        if (tick % 10 != 0)
            return;
        foreach (var stand in _stands)
        {
            int x = (int)Math.Floor(stand.X), z = (int)Math.Floor(stand.Z);
            if (stand.Y > Chunk.MinY && stand.World.GetBlock(x, (int)Math.Floor(stand.Y - 0.01), z) is { } below && !BlockPhysics.IsSolid(below))
            {
                stand.Y = Math.Ceiling(stand.Y) - 1; // its floor went away
                Broadcast(stand, EntityPackets.MoveAbsolute(stand.EntityId, stand.X, stand.Y, stand.Z, 0, stand.Yaw, onGround: false));
            }
            Sync(stand);
        }
    }

    /// <summary>A world closes: its armor stands go, already saved.</summary>
    internal void Forget(World world)
    {
        foreach (var stand in _stands.Where(s => s.World == world))
            Broadcast(stand, Packets.RemoveActor(stand.EntityId));
        _stands.RemoveAll(s => s.World == world);
    }

    public void Forget(BedrockConnection player)
    {
        foreach (var stand in _stands)
            stand.Viewers.Remove(player);
    }

    private void Sync(ArmorStand stand)
    {
        foreach (var player in server.Players)
        {
            var visible = player.IsInGame && player.World == stand.World
                          && Math.Abs(player.Position.X - stand.X) < MobManager.ViewDistance && Math.Abs(player.Position.Z - stand.Z) < MobManager.ViewDistance;
            if (visible && stand.Viewers.Add(player))
                player.Send([EntityPackets.AddActor(stand.EntityId, "minecraft:armor_stand", stand.X, stand.Y, stand.Z, stand.Yaw, 6, 6, 0, Width, Height,
                    EntityPackets.FlagHasCollision | EntityPackets.FlagGravity), EntityPackets.ArmorStandPose(stand.EntityId, stand.Pose), .. ItemPackets(stand)]);
            else if (!visible && stand.Viewers.Remove(player))
                player.Send(Packets.RemoveActor(stand.EntityId));
        }
    }

    private static byte[][] ItemPackets(ArmorStand stand) =>
    [
        InventoryPackets.MobArmourEquipment(stand.EntityId, stand.Items[0], stand.Items[1], stand.Items[2], stand.Items[3]),
        InventoryPackets.MobEquipment(stand.EntityId, stand.Items[4], 0, 0),
        InventoryPackets.MobEquipment(stand.EntityId, stand.Items[5], 0, 0, InventoryPackets.WindowOffhand),
    ];

    private static void ShowItems(ArmorStand stand)
    {
        foreach (var packet in ItemPackets(stand))
            Broadcast(stand, packet);
    }

    private static void Broadcast(ArmorStand stand, byte[] packet)
    {
        foreach (var viewer in stand.Viewers)
            viewer.Send(packet);
    }

    // --- Saving ---

    private sealed record SavedStand(double X, double Y, double Z, float Yaw, int Pose, List<PlayerData.SavedStack> Items);

    public void Load(World world)
    {
        var path = Path.Combine(world.Folder, "armor_stands.json");
        world.FinishWrites();
        if (!File.Exists(path))
            return;
        try
        {
            foreach (var s in JsonSerializer.Deserialize<List<SavedStand>>(File.ReadAllBytes(path)) ?? [])
            {
                var stand = new ArmorStand(server.NextEntityId(), world, s.X, s.Y, s.Z, s.Yaw) { Pose = s.Pose };
                PlayerData.Load(stand.Items, s.Items);
                _stands.Add(stand);
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            server.Logger.Warn($"Could not read {path} ({e.Message}): its armor stands are lost.");
        }
    }

    public void Save(World world)
    {
        var saved = _stands.Where(s => s.World == world).Select(s => new SavedStand(s.X, s.Y, s.Z, s.Yaw, s.Pose, PlayerData.Save(s.Items))).ToList();
        world.WriteLater(Path.Combine(world.Folder, "armor_stands.json"), JsonSerializer.SerializeToUtf8Bytes(saved), replaceOnly: saved.Count == 0);
    }
}
