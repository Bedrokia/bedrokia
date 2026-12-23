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
/// What bundles hold: kept in the item's NBT under a key of ours, as shulker box items do, never sent to a client. The client
/// gets a "bundle_id" instead, and the contents as a container of that id: format of Geyser (MIT), BundleCache.java.
/// Oldest item first.
/// </summary>
public static class Bundles
{
    private const string ItemsKey = "bedrokia_bundle", IdKey = "bundle_id";
    public const int Slots = 64;

    // Not to give a new bundle the id a saved one got before the restart.
    private static readonly long Epoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static bool IsBundle(ItemStack? stack) => stack is not null && stack.MaxCount == 1 && stack.Type.Name.EndsWith("bundle") && stack.Type.Name.StartsWith("minecraft:");

    public static int IdOf(ItemStack bundle) =>
        bundle.Nbt?.GetValueOrDefault(IdKey) is int id ? id : (int)((Epoch + bundle.NetworkId) & int.MaxValue);

    internal static List<ItemStack> Read(OrderedDictionary<string, object>? nbt)
    {
        if (nbt?.GetValueOrDefault(ItemsKey) is not string json || JsonSerializer.Deserialize<List<PlayerData.SavedStack>>(json) is not { } saved)
            return [];
        var items = new Inventory(Slots);
        PlayerData.Load(items, saved);
        return [.. items.Slots.OfType<ItemStack>()];
    }

    /// <summary>The same bundle (same stack network id: the client is not told of a new one) with other contents.</summary>
    internal static ItemStack With(ItemStack bundle, List<ItemStack> contents)
    {
        var nbt = bundle.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(bundle.Nbt);
        nbt[IdKey] = IdOf(bundle);
        var items = new Inventory(Slots);
        for (var i = 0; i < contents.Count; i++)
            items[i] = contents[i];
        if (contents.Count > 0)
            nbt[ItemsKey] = JsonSerializer.Serialize(PlayerData.Save(items));
        else
            nbt.Remove(ItemsKey);
        return bundle.WithContents(nbt, contents);
    }

    /// <summary>The NBT the client gets.</summary>
    internal static OrderedDictionary<string, object> ClientNbt(ItemStack bundle)
    {
        var nbt = bundle.Nbt is null ? new OrderedDictionary<string, object>() : new OrderedDictionary<string, object>(bundle.Nbt);
        nbt.Remove(ItemsKey);
        nbt[IdKey] = IdOf(bundle);
        return nbt;
    }

    // Part of a bundle one item fills: a stack of any item fills it whole; a bundle weighs what it holds, plus 1/16.
    private static double Weight(ItemStack item) => IsBundle(item) ? 1 / 16.0 + Fill(item) : 1.0 / item.MaxCount;

    private static double Fill(ItemStack bundle) => bundle.Contents.Sum(i => Weight(i) * i.Count);

    /// <summary>How many of this stack still fit.</summary>
    public static int Room(ItemStack bundle, ItemStack stack) =>
        stack.Type.Name.EndsWith("shulker_box") ? 0 : Math.Clamp((int)Math.Floor((1 - Fill(bundle)) / Weight(stack) + 1e-6), 0, stack.Count);

    internal static ItemStack Insert(ItemStack bundle, ItemStack stack, int count)
    {
        var contents = bundle.Contents.ToList();
        var same = IsBundle(stack) ? -1 : contents.FindIndex(i => i.StacksWith(stack));
        if (same >= 0)
        {
            count += contents[same].Count;
            contents.RemoveAt(same);
        }
        contents.Add(stack.Split(count));
        return With(bundle, contents);
    }

    internal static ItemStack Remove(ItemStack bundle, int slot, int count)
    {
        var contents = bundle.Contents.ToList();
        if (contents[slot].Count > count)
            contents[slot] = contents[slot].Split(contents[slot].Count - count);
        else
            contents.RemoveAt(slot);
        return With(bundle, contents);
    }

    // InventoryContent (49) for window 125, all 64 slots, named by the bundle's id; the bundle itself is the storage item.
    internal static byte[] ContentPacket(ItemStack bundle)
    {
        var w = new BedrockWriter().VarUInt32(49).VarUInt32(125).VarUInt32(Slots);
        for (var i = 0; i < Slots; i++)
            ItemStack.WriteInstance(w, i < bundle.Contents.Count ? bundle.Contents[i] : null);
        w.Byte(Network.PlayerInventory.ContainerDynamic).Bool(true).Int32(IdOf(bundle));
        ItemStack.WriteInstance(w, bundle);
        return w.ToArray();
    }

    // ContainerRegistryCleanup: the client forgets the contents of a bundle that left. Layout from gophertunnel (MIT).
    internal static byte[] ForgetPacket(int id) =>
        new BedrockWriter().VarUInt32(CleanupId).VarUInt32(1).Byte(Network.PlayerInventory.ContainerDynamic).Bool(true).Int32(id).ToArray();

    private const uint CleanupId = 317;
}
