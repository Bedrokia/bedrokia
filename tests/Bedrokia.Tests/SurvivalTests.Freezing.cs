using Bedrokia.Server;
using Bedrokia.Server.Entities;
using Bedrokia.Server.Game;

namespace Bedrokia.Tests;

/// <summary>The Freezing effect, powder snow on mobs, and the frostbite conversions.</summary>
public partial class SurvivalTests
{
    private static void Tick(BedrokiaServer server, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            server.Mobs.Tick(server.CurrentTick++);
    }

    [Fact]
    public void Freezing_slows_then_hurts_and_does_not_add_up_with_snow()
    {
        var (server, player) = Arena();
        player.AddEffect(new EffectInstance(EffectType.Freezing, 0, 2000));
        Assert.Equal(0, Lost(player, 70));
        Assert.Equal(0.075f, player.CurrentSpeed, 4);
        Assert.Equal(0, Lost(player, 60));
        Put(server, "powder_snow");
        Assert.Equal(2, Lost(player, 80));
        Assert.Equal(0.05f, player.CurrentSpeed, 4);
        player.Inventory.Armour[3] = ItemStack.Of("leather_boots");
        Assert.Equal(0, Lost(player, 200));
        Assert.Equal(0.1f, player.CurrentSpeed, 4);
        Assert.NotNull(player.GetEffect(EffectType.Freezing));
    }

    [Fact]
    public void Freezing_potions_are_brewed_from_ice_balls()
    {
        var awkward = new ItemStack(Items.ByName("minecraft:potion")!, 1, 4);
        var potion = Brewing.Result(awkward, ItemStack.Of("ice_ball"))!;
        Assert.Equal(47, potion.Meta);
        Assert.Equal(48, Brewing.Result(potion, ItemStack.Of("redstone"))!.Meta);
        Assert.Equal((EffectType.Freezing, 900), (StatusEffects.FromPotionMeta(47)!.Type, StatusEffects.FromPotionMeta(47)!.DurationTicks));
        Assert.Equal(1800, StatusEffects.FromPotionMeta(48)!.DurationTicks);
    }

    [Fact]
    public void Freezing_hurts_mobs_but_not_the_undead()
    {
        var (server, _) = Arena();
        Mob Frozen(MobKind kind, float x)
        {
            var mob = server.Mobs.Spawn(kind, x, Floor, 4, server.World)!;
            server.Mobs.AddEffect(mob, new EffectInstance(EffectType.Freezing, 0, 2000));
            return mob;
        }
        Mob cow = Frozen(MobKind.Cow, 3.5f), strider = Frozen(MobKind.Strider, 8.5f), frostbite = Frozen(MobKind.Frostbite, 13.5f);
        Assert.Null(frostbite.Effects);
        Tick(server, 120);
        Assert.Equal(cow.MaxHealth, cow.Health);
        Tick(server, 80);
        Assert.InRange(cow.MaxHealth - cow.Health, 1, 2);
        Assert.Equal(5 * (cow.MaxHealth - cow.Health), strider.MaxHealth - strider.Health);
    }

    [Fact]
    public void Zombies_in_powder_snow_become_frostbites_and_frostbites_in_water_zombies()
    {
        var (server, player) = Arena();
        player.SetGameMode(Bedrokia.Server.Core.GameMode.Creative); // not chased
        void Fill(string block)
        {
            for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            for (var y = Floor; y < Floor + 3; y++)
                server.World.SetBlock(x, y, z, Blocks.ByName(block)!);
        }
        Fill("powder_snow");
        var zombie = server.Mobs.Spawn(MobKind.Zombie, 8.5, Floor, 8.5, server.World)!;
        zombie.Baby = true;
        Tick(server, 300);
        Assert.True((zombie.Flags & EntityPackets.FlagShaking) != 0);
        Fill("air"); // leaving the snow stops it
        Tick(server, 5);
        Assert.Equal(0, zombie.SnowTicks);
        Fill("powder_snow");
        Tick(server, 445);
        var frostbite = Assert.Single(server.Mobs.All);
        Assert.Equal((MobKind.Frostbite, true), (frostbite.Kind, frostbite.Baby));
        Fill("water");
        frostbite.WetTicks = 890;
        Tick(server, 15);
        Assert.Equal(MobKind.Zombie, Assert.Single(server.Mobs.All).Kind);
    }
}
