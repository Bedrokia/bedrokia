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

namespace Bedrokia.Server.Game;

/// <summary>
/// Extra data attached to a block (Bedrock "block actor"): container contents, furnace progress, bed colour.
/// The client needs one for chests, beds, furnaces... to draw them. Ids and NBT from Dragonfly (MIT) block/*.go.
/// </summary>
public sealed class BlockEntity(string id, int slots)
{
    /// <summary>Bedrock block actor id: Chest, Barrel, EnderChest, Furnace, BlastFurnace, Smoker, Bed.</summary>
    public string Id { get; } = id;

    /// <summary>Contents of containers (null for beds and ender chests, whose items belong to each player).</summary>
    public Inventory? Items { get; } = slots > 0 ? new Inventory(slots) : null;

    /// <summary>Bed colour (0 white .. 15 black, Bedrock dye order).</summary>
    public byte Colour { get; set; } = 14; // red

    /// <summary>
    /// Kept for the server only: neither Dragonfly nor gophertunnel (MIT) says what the client reads in these, and wrong
    /// block entity data crashes it.
    /// </summary>
    internal bool Hidden => Id is "Crafter" or "ChiseledBookshelf" or "Conduit";

    /// <summary>NBT of its own, saved and sent as it is: sign texts, the pattern of a banner, the other half of a double chest.</summary>
    public OrderedDictionary<string, object> Data { get; private init; } = [];

    // Furnaces: ticks cooked so far, fuel ticks left and the total of the current fuel.
    // Brewing stands: ticks left to brew, brews left and the total of the current blaze powder.
    public int CookTicks, BurnTicks, BurnDuration;

    // The running fight of a trial spawner; not saved: it starts again.
    internal BedrokiaServer.Trial? Trial;

    // Custom blocks that work as furnaces (plugins, e.g. AntaCore's tiered furnaces): their cooking speed.
    private static readonly Dictionary<string, float> FurnaceSpeeds = [];

    /// <summary>
    /// Makes the custom block <paramref name="blockId"/> a furnace: same window, fuels and recipes as the vanilla one,
    /// cooking <paramref name="speed"/> times as fast (AntaCore: 1 + 2 x (speed - 1) cook ticks a tick, on average when that is not whole). A
    /// "...:lit" property (0/1) of the block, if any, is set while it burns.
    /// </summary>
    public static void RegisterFurnace(string blockId, float speed) => FurnaceSpeeds[blockId] = Math.Max(1, speed);

    /// <summary>The cooking speed of a custom furnace, or null when the block is not one.</summary>
    public static float? FurnaceSpeed(string? blockName) => blockName is not null && FurnaceSpeeds.TryGetValue(blockName, out var speed) ? speed : null;

    /// <summary>The block entity a block needs, or null.</summary>
    public static BlockEntity? For(BlockType block) => FurnaceSpeeds.ContainsKey(block.Name) ? new BlockEntity("Furnace", 3) :
        !block.Name.StartsWith("minecraft:") ? null : block.Name["minecraft:".Length..] switch
        {
            "chest" or "trapped_chest" => new BlockEntity("Chest", 27),
            var n when n.EndsWith("copper_chest") => new BlockEntity("Chest", 27),
            "barrel" => new BlockEntity("Barrel", 27),
            "ender_chest" => new BlockEntity("EnderChest", 0),
            "furnace" or "lit_furnace" => new BlockEntity("Furnace", 3),
            "blast_furnace" or "lit_blast_furnace" => new BlockEntity("BlastFurnace", 3),
            "smoker" or "lit_smoker" => new BlockEntity("Smoker", 3),
            "bed" => new BlockEntity("Bed", 0),
            "hopper" => new BlockEntity("Hopper", 5),
            "noteblock" => new BlockEntity("Music", 0), // Data: "note", its pitch
            "piston" or "sticky_piston" => new BlockEntity("PistonArm", 0) { Data = Redstone.PistonData(0, block.Name == "minecraft:sticky_piston") },
            "dispenser" => new BlockEntity("Dispenser", 9),
            "dropper" => new BlockEntity("Dropper", 9),
            "brewing_stand" => new BlockEntity("BrewingStand", 5),
            "beacon" => new BlockEntity("Beacon", 0) { Data = new() { ["Levels"] = 0 } },
            "frame" => new BlockEntity("ItemFrame", 0) { Data = new() { ["ItemDropChance"] = 1f, ["ItemRotation"] = (byte)0 } },
            "glow_frame" => new BlockEntity("GlowItemFrame", 0) { Data = new() { ["ItemDropChance"] = 1f, ["ItemRotation"] = (byte)0 } },
            "campfire" or "soul_campfire" => new BlockEntity("Campfire", 0), // Data: "Item1" to "Item4", "ItemTime1"... ticks left
            "jukebox" => new BlockEntity("Jukebox", 0),
            "lectern" => new BlockEntity("Lectern", 0) { Data = new() { ["hasBook"] = (byte)0, ["page"] = 0 } },
            "decorated_pot" => new BlockEntity("DecoratedPot", 0) { Data = new() { ["sherds"] = new NbtList(8, [.. BedrokiaServer.PotSherds(null)]) } },
            "crafter" => new BlockEntity("Crafter", 9),
            "chiseled_bookshelf" => new BlockEntity("ChiseledBookshelf", 6),
            var n when n.EndsWith("_shelf") => new BlockEntity("Shelf", 3),
            "conduit" => new BlockEntity("Conduit", 0),
            "mob_spawner" => new BlockEntity("MobSpawner", 0),
            "trial_spawner" => new BlockEntity("TrialSpawner", 0),
            "vault" => new BlockEntity("Vault", 0),
            // Data as Geyser (MIT) sends it (CopperBlockEntityTranslator.java). Pose: 0 standing, 1 sitting, 2 running, 3 star.
            var n when n.EndsWith("copper_golem_statue") => new BlockEntity("CopperGolemStatue", 0) { Data = new() { ["isMovable"] = (byte)0, ["Pose"] = 0 } },
            "standing_banner" or "wall_banner" => new BlockEntity("Banner", 0),
            // Data: "Rotation" in degrees when on the ground (Dragonfly, MIT, block/skull.go; 255: the block tells the type).
            var n when n.EndsWith("_skull") || n.EndsWith("_head") => new BlockEntity("Skull", 0) { Data = new() { ["SkullType"] = (byte)255, ["Rotation"] = 0f } },
            var n when n.EndsWith("shulker_box") => new BlockEntity("ShulkerBox", 27),
            var n when n.EndsWith("hanging_sign") => new BlockEntity("HangingSign", 0),
            var n when n.EndsWith("standing_sign") || n.EndsWith("wall_sign") => new BlockEntity("Sign", 0),
            _ => null,
        };

    /// <summary>The item of a broken shulker box or banner: it keeps the contents, or the patterns.</summary>
    internal ItemStack OnItem(ItemStack item)
    {
        var nbt = item.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(item.Nbt);
        if (Id == "Banner")
        {
            if (Data.TryGetValue("Patterns", out var patterns))
                nbt["Patterns"] = patterns;
            return new ItemStack(item.Type, item.Count, (short)Convert.ToInt32(Data.GetValueOrDefault("Base", 0)), item.BlockRuntimeId, nbt.Count > 0 ? nbt : null);
        }
        if (Id != "ShulkerBox" || PlayerData.Save(Items!) is not { Count: > 0 } saved)
            return item;
        // "Items" is what clients read for the tooltip; the block state travels as this server's own key.
        nbt["Items"] = new NbtList(10, [.. saved.Select(object (s) =>
        {
            var entry = new OrderedDictionary<string, object> { ["Name"] = s.Item, ["Count"] = (byte)s.Count, ["Damage"] = s.Meta, ["Slot"] = (byte)s.Slot };
            if (Items![s.Slot]!.Nbt is { Count: > 0 } tag)
                entry["tag"] = tag;
            if (s.Block is not null)
                entry["bedrokia_block"] = s.Block;
            return entry;
        })]);
        return new ItemStack(item.Type, item.Count, item.Meta, item.BlockRuntimeId, nbt);
    }

    /// <summary>Contents of a shulker box item, back into this placed box.</summary>
    internal void LoadItemNbt(ItemStack item)
    {
        if (Items is null || item.Nbt?.GetValueOrDefault("Items") is not NbtList list)
            return;
        foreach (var entry in list.Values.OfType<OrderedDictionary<string, object>>())
        {
            if (entry.GetValueOrDefault("Name") is not string name || Game.Items.ByName(name) is not { } type)
                continue;
            var block = entry.GetValueOrDefault("bedrokia_block") is string key ? Blocks.ByKeyOrClosest(key) : Blocks.ByName(name);
            Items[Convert.ToInt32(entry.GetValueOrDefault("Slot", 0))] = new ItemStack(type, Convert.ToInt32(entry.GetValueOrDefault("Count", 1)),
                Convert.ToInt16(entry.GetValueOrDefault("Damage", 0)), block?.NetworkId ?? 0, entry.GetValueOrDefault("tag") as OrderedDictionary<string, object>);
        }
    }

    /// <summary>Whether a player or a hopper may put <paramref name="stack"/> in this slot of a container.</summary>
    public static bool Accepts(string kind, int slot, ItemStack stack) => kind switch
    {
        "ChiseledBookshelf" => stack.Type.Name is "minecraft:book" or "minecraft:writable_book" or "minecraft:written_book" or "minecraft:enchanted_book",
        "ShulkerBox" => !stack.Type.Name.EndsWith("shulker_box"),
        "BrewingStand" => slot switch
        {
            0 => Brewing.IsIngredient(stack),
            4 => stack.Type.Name == "minecraft:blaze_powder",
            _ => Brewing.IsBottle(stack),
        },
        _ => true,
    };

    /// <summary>What the client receives (no contents: those are sent when the container is opened).</summary>
    public OrderedDictionary<string, object> NetworkNbt(int x, int y, int z)
    {
        // A vault has neither id nor position (Geyser, VaultBlockEntityTranslator.java).
        OrderedDictionary<string, object> nbt = Id == "Vault" ? [] : new() { ["id"] = Id, ["x"] = x, ["y"] = y, ["z"] = z, ["isMovable"] = (byte)1 };
        if (Id == "Bed")
            nbt["color"] = Colour;
        if (Id == "Chest")
            nbt["Findable"] = (byte)0;
        // Geyser (MIT), ShelfBlockEntityTranslator.java: the place on the shelf is the one in the list, empty ones included.
        if (Id == "Shelf")
            nbt["Items"] = new NbtList(10, [.. Items!.Slots.Select(object (s) => s is null
                ? new OrderedDictionary<string, object> { ["Name"] = "", ["Count"] = (byte)0, ["Damage"] = (short)0 } : ItemNbt.Write(s))]);
        foreach (var (key, value) in Data)
            if (key[0] != '_') // the server's own: who opened a vault, what is left to eject
                nbt[key] = value;
        return nbt;
    }

    internal void Write(BinaryWriter w)
    {
        // After the id, so that chunks saved before it existed still load.
        w.Write(Data.Count == 0 ? Id : Id + '\0' + Convert.ToBase64String(Nbt.Write(Data, network: false)));
        w.Write(Items?.Size ?? 0);
        w.Write(Colour);
        w.Write(CookTicks);
        w.Write(BurnTicks);
        w.Write(BurnDuration);
        w.Write(Items is null ? "" : JsonSerializer.Serialize(PlayerData.Save(Items)));
    }

    internal static BlockEntity Read(BinaryReader r)
    {
        var id = r.ReadString().Split('\0');
        var entity = new BlockEntity(id[0], r.ReadInt32())
        {
            Data = id.Length > 1 ? Nbt.ReadAll(Convert.FromBase64String(id[1]), network: false)[0] : [],
            Colour = r.ReadByte(),
            CookTicks = r.ReadInt32(),
            BurnTicks = r.ReadInt32(),
            BurnDuration = r.ReadInt32(),
        };
        var items = r.ReadString();
        if (entity.Items is not null && items.Length > 0)
            PlayerData.Load(entity.Items, JsonSerializer.Deserialize<List<PlayerData.SavedStack>>(items) ?? []);
        return entity;
    }

    /// <summary>BlockActorData packet (id 56): position and network NBT, sent when a block entity appears or changes.</summary>
    public static byte[] DataPacket(int x, int y, int z, BlockEntity entity) =>
        new BedrockWriter().VarUInt32(56).VarInt32(x).VarInt32(y).VarInt32(z) // BlockPos: signed varints (gophertunnel)
            .Bytes(Nbt.Write(entity.NetworkNbt(x, y, z), network: true)).ToArray();
}
