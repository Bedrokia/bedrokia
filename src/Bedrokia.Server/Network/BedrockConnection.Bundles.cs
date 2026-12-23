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

using Bedrokia.Server.Events;
using Bedrokia.Server.Game;

namespace Bedrokia.Server.Network;

public sealed partial class BedrockConnection
{
    private readonly Dictionary<int, ItemStack> _bundlesSent = [];
    private readonly HashSet<int> _bundlesSeen = [];

    /// <summary>The client may show wrong contents (a request was refused): all of them are sent again.</summary>
    internal void ResendBundles() => _bundlesSent.Clear();

    /// <summary>Each tick: the contents of the bundles this player sees and does not know yet, and the end of those gone.</summary>
    internal void SyncBundles()
    {
        _bundlesSeen.Clear();
        See(Inventory.Main);
        See(Inventory.Offhand);
        Show(Inventory.Ui[0]);
        if (Inventory.OpenContainer is { } open)
            See(open.Items);
        if (_bundlesSent.Count == _bundlesSeen.Count)
            return;
        foreach (var id in _bundlesSent.Keys.Where(id => !_bundlesSeen.Contains(id)).ToList())
        {
            _bundlesSent.Remove(id);
            Send(Bundles.ForgetPacket(id));
        }

        void See(Inventory items)
        {
            for (var slot = 0; slot < items.Size; slot++)
                Show(items[slot]);
        }
        void Show(ItemStack? stack)
        {
            if (stack is null || !Bundles.IsBundle(stack))
                return;
            var id = Bundles.IdOf(stack);
            _bundlesSeen.Add(id);
            foreach (var inner in stack.Contents)
                Show(inner);
            if (_bundlesSent.TryGetValue(id, out var sent) && ReferenceEquals(sent, stack))
                return;
            _bundlesSent[id] = stack;
            Send(Bundles.ContentPacket(stack));
        }
    }

    // A bundle used in the air drops the last thing put in it.
    private bool EmptyBundle()
    {
        if (Inventory.Held is not { } bundle || !Bundles.IsBundle(bundle))
            return false;
        if (bundle.Contents.Count == 0)
            return true;
        var last = bundle.Contents.Count - 1;
        var stack = bundle.Contents[last];
        if (_server.Events.OnPlayerDropItem(new PlayerDropItemEvent(this, stack)))
        {
            Inventory.Main[Inventory.SelectedSlot] = Bundles.Remove(bundle, last, stack.Count);
            DropFromHand(stack.Split(stack.Count));
            _server.PlaySound("bundle.drop_contents", Position.X, Position.Y, Position.Z, World);
        }
        return true;
    }
}
