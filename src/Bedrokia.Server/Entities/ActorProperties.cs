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

namespace Bedrokia.Server.Entities;

/// <summary>
/// The synced properties of vanilla entities (packet 165, one per entity): the client needs the list before it reads
/// their values, which go by index. Names and layout as Geyser (MIT) sends them, entity/properties/GeyserEntityProperties.java.
/// </summary>
internal static class ActorProperties
{
    private static readonly string[] Archetypes = ["none", "bouncy", "regular", "slow_bouncy", "slow_flat", "fast_flat", "light", "fast_sliding", "slow_sliding",
        "sticky", "high_resistance", "explosive", "hot"];

    /// <summary>What a sulfur cube holding this item is, as its synced property counts them: 0 for none or an item it does not take.</summary>
    internal static int ArchetypeOf(string? item) => item is null ? 0
        : Math.Max(0, Array.FindIndex(Archetypes, a => Game.Recipes.Tags.TryGetValue("minecraft:sulfur_cube_archetype_" + a, out var items) && items.Contains(item)));

    internal static readonly OrderedDictionary<string, object>[] All =
    [
        Entity("minecraft:copper_golem",
            Enum("minecraft:chest_interaction", "none", "take", "take_fail", "put", "put_fail"),
            Bool("minecraft:has_flower"),
            Enum("minecraft:oxidation_level", "unoxidized", "exposed", "weathered", "oxidized")),
        Entity("minecraft:happy_ghast", Bool("minecraft:can_move")),
        Entity("minecraft:sulfur_cube", Enum("minecraft:sulfur_cube_archetype", Archetypes)),
    ];

    internal static readonly byte[][] Packets = [.. All.Select(Bedrokia.Protocol.Packets.SyncActorProperty)];

    private static OrderedDictionary<string, object> Entity(string id, params object[] properties) =>
        new() { ["properties"] = new NbtList(Nbt.Compound, [.. properties]), ["type"] = id };

    private static OrderedDictionary<string, object> Bool(string name) => new() { ["name"] = name, ["type"] = 2 };

    private static OrderedDictionary<string, object> Enum(string name, params string[] values) =>
        new() { ["enum"] = new NbtList(Nbt.String, [.. values]), ["name"] = name, ["type"] = 3 };
}
