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
    internal static readonly OrderedDictionary<string, object>[] All =
    [
        Entity("minecraft:copper_golem",
            Enum("minecraft:chest_interaction", "none", "take", "take_fail", "put", "put_fail"),
            Bool("minecraft:has_flower"),
            Enum("minecraft:oxidation_level", "unoxidized", "exposed", "weathered", "oxidized")),
    ];

    internal static readonly byte[][] Packets = [.. All.Select(Bedrokia.Protocol.Packets.SyncActorProperty)];

    private static OrderedDictionary<string, object> Entity(string id, params object[] properties) =>
        new() { ["properties"] = new NbtList(Nbt.Compound, [.. properties]), ["type"] = id };

    private static OrderedDictionary<string, object> Bool(string name) => new() { ["name"] = name, ["type"] = 2 };

    private static OrderedDictionary<string, object> Enum(string name, params string[] values) =>
        new() { ["enum"] = new NbtList(Nbt.String, [.. values]), ["name"] = name, ["type"] = 3 };
}
