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

using Bedrokia.Server.Game;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Entities;

// Frostbites throwing ice balls. Values from bedrock-samples' frostbite.json.
public sealed partial class MobManager
{
    private static readonly Lazy<ItemStack?> IceBall = new(() => ItemStack.Of("ice_ball"));

    // One frostbite in four holds an ice ball and throws it from afar. The entity id decides, so nothing has to be saved.
    // ponytail: after a restart the ids change and so does which of them throw; save it in MobState if that is ever noticed.
    internal static bool ThrowsIce(Mob mob) => mob.Kind == MobKind.Frostbite && mob.EntityId % 4 == 0;

    private bool ThrowIceBall(Mob mob, BedrockConnection target, double distance)
    {
        if (!ThrowsIce(mob) || distance is < 3 or > 16 || !LineOfSight(mob, target))
            return false;
        if (mob.AttackCooldown > 0 || distance < 5)
            return distance >= 5;
        mob.AttackCooldown = server.Config.Difficulty switch { Core.Difficulty.Easy => 60, Core.Difficulty.Hard => _random.Next(15, 31), _ => _random.Next(20, 41) };
        var from = new System.Numerics.Vector3((float)mob.X, (float)(mob.Y + mob.Height * 0.85), (float)mob.Z);
        float dx = target.Position.X - from.X, dz = target.Position.Z - from.Z;
        var direction = System.Numerics.Vector3.Normalize(new(dx, target.Position.Y - 0.6f - from.Y + MathF.Sqrt(dx * dx + dz * dz) * 0.1f, dz));
        server.Projectiles.Shoot(mob, ProjectileManager.IceBall, from + direction * 0.5f, direction * 1.5f, 0);
        return true;
    }
}
