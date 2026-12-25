using Bedrokia.Server;
using Bedrokia.Server.Core;

namespace Bedrokia.Tests;

public class WorldSaveEventTests
{
    // Never fired before: a plugin that keeps items (drawers) could not save them with the chests and the players.
    [Fact]
    public void Plugins_are_told_when_the_world_is_saved()
    {
        using var logger = new Logger(LogLevel.Error, null);
        var server = new BedrokiaServer(new ServerConfig { WorldsDirectory = TestWorlds.NewDirectory(), Port = 0, OnlineMode = false }, logger);
        server.InitWorldForTesting();
        var saved = new List<object>();
        server.Events.WorldSave += e => saved.Add(e.World);
        server.Commands.Dispatch(new Bedrokia.Server.Commands.CommandSender("Console", true, _ => { }), "save-all");
        Assert.Equal(server.Worlds.Count(), saved.Count);
        Assert.Contains(server.World, saved);
    }
}
