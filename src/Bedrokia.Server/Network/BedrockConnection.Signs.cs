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

namespace Bedrokia.Server.Network;

/// <summary>Sign texts (NBT as Dragonfly block/sign.go, MIT), and two slabs becoming a double one.</summary>
public sealed partial class BedrockConnection
{
    private const uint OpenSignId = 303;
    private const int MaxSignText = 512, MaxSignLines = 4;

    // The sign this player is writing on: the client's text is taken for that one only.
    private (World World, int X, int Y, int Z)? _editingSign;

    private void EditSign(int x, int y, int z, bool front)
    {
        _editingSign = (World, x, y, z);
        Send(new BedrockWriter().VarUInt32(OpenSignId).VarInt32(x).VarInt32(y).VarInt32(z).Bool(front).ToArray());
    }

    // A dye, ink or honeycomb in hand is used on the sign instead (UseItemOnSign).
    private bool UseSign(int x, int y, int z, int face)
    {
        if (World.GetBlockEntity(x, y, z) is not { Id: "Sign" or "HangingSign" } sign || IsSignItem(Inventory.Held))
            return false;
        if (Convert.ToInt32(sign.Data.GetValueOrDefault("IsWaxed", (byte)0)) == 0 && !SpawnProtected(x, z))
            EditSign(x, y, z, SignFront(x, y, z));
        return true;
    }

    private static bool IsSignItem(ItemStack? item) => item is not null
        && (item.Type.Name is "minecraft:honeycomb" or "minecraft:glow_ink_sac" or "minecraft:ink_sac" || Loom.DyeIndex(item.Type.Name) >= 0);

    // True when the player stands on the side the sign faces.
    private bool SignFront(int x, int y, int z)
    {
        var states = World.GetBlock(x, y, z)!.States;
        double angle; // the yaw the front faces: 0 south, 90 west
        if (states.TryGetValue("ground_sign_direction", out var turn) && Convert.ToInt32(states.GetValueOrDefault("hanging", (byte)0)) == Convert.ToInt32(states.GetValueOrDefault("attached_bit", (byte)0)))
            angle = Convert.ToInt32(turn) * 22.5;
        else
            angle = Convert.ToInt32(states.GetValueOrDefault("facing_direction", 3)) switch { 2 => 180, 4 => 90, 5 => 270, _ => 0 };
        var radians = angle * Math.PI / 180;
        return -Math.Sin(radians) * (Position.X - x - 0.5) + Math.Cos(radians) * (Position.Z - z - 0.5) >= 0;
    }

    private static OrderedDictionary<string, object> SignSide(BlockEntity sign, bool front)
    {
        var key = front ? "FrontText" : "BackText";
        if (sign.Data.GetValueOrDefault(key) is OrderedDictionary<string, object> side)
            return side;
        var created = new OrderedDictionary<string, object>
        {
            ["SignTextColor"] = unchecked((int)0xff000000), ["IgnoreLighting"] = (byte)0, ["Text"] = "", ["TextOwner"] = "",
        };
        sign.Data[key] = created;
        return created;
    }

    private void SignChanged(int x, int y, int z, BlockEntity sign)
    {
        sign.Data.TryAdd("IsWaxed", (byte)0);
        SignSide(sign, true);
        SignSide(sign, false);
        World.SetBlockEntity(x, y, z, sign); // also marks the chunk to be saved and sent again
        _server.BroadcastIn(World, BlockEntity.DataPacket(x, y, z, sign));
    }

    // The whole block entity comes from the client: only the text of the side that changed is taken from it.
    private void OnSignText(int x, int y, int z, ReadOnlySpan<byte> nbt)
    {
        if (_editingSign != (World, x, y, z) || nbt.Length > 16384 || World.GetBlockEntity(x, y, z) is not { Id: "Sign" or "HangingSign" } sign
            || Convert.ToInt32(sign.Data.GetValueOrDefault("IsWaxed", (byte)0)) != 0)
            return;
        _editingSign = null;
        var (dx, dy, dz) = (x + 0.5 - Position.X, y + 0.5 - Position.Y, z + 0.5 - Position.Z);
        if (dx * dx + dy * dy + dz * dz > MaxReach * MaxReach)
            return;
        OrderedDictionary<string, object> sent;
        try
        {
            sent = Nbt.ReadAll(nbt, network: true)[0];
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException or IndexOutOfRangeException)
        {
            return;
        }
        foreach (var front in new[] { true, false })
        {
            if ((sent.GetValueOrDefault(front ? "FrontText" : "BackText") as OrderedDictionary<string, object>)?.GetValueOrDefault("Text") is not string text)
                continue;
            var side = SignSide(sign, front);
            text = string.Join('\n', (text.Length > MaxSignText ? text[..MaxSignText] : text).Split('\n').Take(MaxSignLines));
            if (text == (string)side["Text"])
                continue;
            if (_server.Events.HasSignChange)
            {
                var ev = new SignChangeEvent(this, new BlockPos(x, y, z), front, text);
                if (!_server.Events.OnSignChange(ev))
                    continue;
                text = ev.Text;
            }
            side["Text"] = text;
        }
        SignChanged(x, y, z, sign);
    }

    // Dyes colour the text, glow ink lights it, ink puts it out, honeycomb locks the sign.
    private bool UseItemOnSign(string item, int x, int y, int z)
    {
        if (!IsSignItem(Inventory.Held) || World.GetBlockEntity(x, y, z) is not { Id: "Sign" or "HangingSign" } sign || SpawnProtected(x, z)
            || Convert.ToInt32(sign.Data.GetValueOrDefault("IsWaxed", (byte)0)) != 0)
            return false;
        var side = SignSide(sign, SignFront(x, y, z));
        if (item == "honeycomb")
            sign.Data["IsWaxed"] = (byte)1;
        else if (item is "glow_ink_sac" or "ink_sac")
            side["IgnoreLighting"] = (byte)(item == "glow_ink_sac" ? 1 : 0);
        else
            side["SignTextColor"] = unchecked((int)(0xff000000 | SignColours[Loom.DyeIndex("minecraft:" + item)]));
        SignChanged(x, y, z, sign);
        if (GameMode != GameMode.Creative)
            Send(Inventory.ConsumeHeld());
        return true;
    }

    // White .. black (Dragonfly item/colour.go RGBA).
    private static readonly uint[] SignColours = [0xf0f0f0, 0xf9801d, 0xc74ebd, 0x3ab3da, 0xfed83d, 0x80c71f, 0xf38baa, 0x474f52, 0x9d9d97, 0x169c9c,
        0x8932b8, 0x3c44aa, 0x835432, 0x5e7c16, 0xb02e26, 0x000000];

    /// <summary>The double block of a slab, or null when the block is not a single slab.</summary>
    internal static BlockType? DoubleSlab(BlockType block)
    {
        if (!block.Name.EndsWith("_slab") || block.Name.Contains("double"))
            return null;
        var name = block.Name.EndsWith("cut_copper_slab") ? block.Name.Replace("cut_copper_slab", "double_cut_copper_slab") : block.Name.Replace("_slab", "_double_slab");
        return Blocks.ByName(name);
    }

    // A slab put on the free half of the same slab: they become one double slab.
    private bool TryMergeSlab(int x, int y, int z, int face, BlockType slab)
    {
        if (DoubleSlab(slab) is not { } full)
            return false;
        static bool Top(BlockType block) => block.States.GetValueOrDefault("minecraft:vertical_half") is "top";
        var at = (X: x, Y: y, Z: z);
        if (World.GetBlock(x, y, z) is not { } clicked || clicked.Name != slab.Name || !(face == 1 && !Top(clicked) || face == 0 && Top(clicked)))
        {
            at = Side(x, y, z, face); // a slab in the cell beside the clicked face
            if (World.GetBlock(at.X, at.Y, at.Z)?.Name != slab.Name)
                return false;
        }
        return MergeInto(at, slab, full);
    }

    // A candle, sea pickle, petal, leaf litter or turtle egg used on some of the same: one more there (Dragonfly candle.go, pink_petals.go).
    private bool TryStack(int x, int y, int z, int face, BlockType piece)
    {
        var at = (X: x, Y: y, Z: z);
        if (World.GetBlock(x, y, z)?.Name != piece.Name)
        {
            if (face != 1)
                return false;
            at.Y++; // clicked on the ground under them
        }
        return World.GetBlock(at.X, at.Y, at.Z) is { } there && there.Name == piece.Name && VanillaPlacement.OneMore(there) is { } more
            && MergeInto(at, piece, more);
    }

    // The held block `slab` goes into the one at `at`, which becomes `full`. True: the click is used, refused or not.
    private bool MergeInto((int X, int Y, int Z) at, BlockType slab, BlockType full)
    {
        var held = Inventory.Held;
        var survival = GameMode != GameMode.Creative;
        var (dx, dy, dz) = (at.X + 0.5 - Position.X, at.Y + 0.5 - (Position.Y - EyeHeight / 2), at.Z + 0.5 - Position.Z);
        if (SpawnProtected(at.X, at.Z) || dx * dx + dy * dy + dz * dz > MaxReach * MaxReach || survival && PlacedBlock(held)?.Name != slab.Name
            || Entities.BlockPhysics.IsSolid(full) && OccupiedByPlayer(at.X, at.Y, at.Z) || !_server.Events.OnPlace(new BlockEvent(this, at.X, at.Y, at.Z, full)))
        {
            ResyncAround(at.X, at.Y, at.Z);
            Send(InventoryPackets.InventorySlot(InventoryPackets.WindowInventory, Inventory.SelectedSlot, held));
            return true;
        }
        _server.SetBlockAndUpdate(at.X, at.Y, at.Z, full, World);
        _server.BroadcastInExcept(World, this, LevelSound("place", at.X + 0.5f, at.Y + 0.5f, at.Z + 0.5f, unchecked((int)full.NetworkId)));
        if (survival)
            Send(Inventory.ConsumeHeld());
        return true;
    }
}
