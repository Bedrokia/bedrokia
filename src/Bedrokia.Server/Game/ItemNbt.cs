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

namespace Bedrokia.Server.Game;

/// <summary>Items kept in the NBT of a block entity (frames, campfires, jukeboxes...), in the disk format of Dragonfly's (MIT) item/item_nbt.go.</summary>
internal static class ItemNbt
{
    private const int BlockVersion = 18168865; // Dragonfly chunk.CurrentBlockVersion

    public static OrderedDictionary<string, object> Write(ItemStack item)
    {
        var nbt = new OrderedDictionary<string, object> { ["Name"] = item.Type.Name, ["Damage"] = item.Meta, ["Count"] = (byte)item.Count };
        if (item.Block is { } block)
            nbt["Block"] = new OrderedDictionary<string, object> { ["name"] = block.Name, ["states"] = new OrderedDictionary<string, object>(block.States), ["version"] = BlockVersion };
        if (item.Nbt is { Count: > 0 } tag)
            nbt["tag"] = tag;
        return nbt;
    }

    public static ItemStack? Read(object? value)
    {
        if (value is not OrderedDictionary<string, object> nbt || nbt.GetValueOrDefault("Name") is not string name || Items.ByName(name) is not { } type)
            return null;
        var block = nbt.GetValueOrDefault("Block") is OrderedDictionary<string, object> b && b.GetValueOrDefault("name") is string blockName
                    && b.GetValueOrDefault("states") is OrderedDictionary<string, object> states
            ? Blocks.ByKeyOrClosest(new BlockType(0, blockName, states).Key) : null;
        return new ItemStack(type, Convert.ToInt32(nbt.GetValueOrDefault("Count", (byte)1)), Convert.ToInt16(nbt.GetValueOrDefault("Damage", (short)0)),
            block?.NetworkId ?? 0, nbt.GetValueOrDefault("tag") as OrderedDictionary<string, object>);
    }
}
