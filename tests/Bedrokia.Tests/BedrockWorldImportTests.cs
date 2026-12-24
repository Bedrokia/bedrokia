using Bedrokia.Protocol;
using Bedrokia.Server.Game;
using Bedrokia.Server.Game.Import;

namespace Bedrokia.Tests;

public class BedrockWorldImportTests
{
    // Vanilla writes how many blocks a section of one block has, PocketMine-MP does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SectionOfOneBlockIsReadWithAndWithoutItsPaletteCount(bool counted)
    {
        var nbt = Nbt.Write(new OrderedDictionary<string, object> { ["name"] = "minecraft:stone", ["states"] = new OrderedDictionary<string, object>() }, network: false);
        byte[] data = [8, 1, 0, .. counted ? new byte[] { 1, 0, 0, 0 } : [], .. nbt];
        var chunk = new Chunk(0, 0);

        BedrockWorldImport.SubChunk(chunk, 4, data, []);

        Assert.Equal("minecraft:stone", chunk.GetBlock(0, 64, 0).Name);
        Assert.Equal("minecraft:stone", chunk.GetBlock(15, 79, 15).Name);
        Assert.True(chunk.GetBlock(0, 80, 0).IsAir);
    }
}
