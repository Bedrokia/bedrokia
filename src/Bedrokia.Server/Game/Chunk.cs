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

using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using Bedrokia.Protocol;
using Bedrokia.Server.Network;

namespace Bedrokia.Server.Game;

/// <summary>
/// A 16×384×16 column of the overworld (y -64..319): 24 sections of 4096 block ids in XZY order, plus one
/// biome per column. Mutated only on the game thread.
/// </summary>
public sealed class Chunk
{
    public const int MinY = -64;
    public const int MaxY = 319;
    public const int Sections = 24;
    private static readonly int[] ValidBits = [1, 2, 3, 4, 5, 6, 8, 16];
    private static readonly byte[] SaveMagic = "NXC1"u8.ToArray();

    private readonly ushort[]?[] _sections = new ushort[Sections][];
    private readonly byte[]?[] _subChunkCache = new byte[Sections][];
    private readonly bool?[] _lit = new bool?[Sections]; // null: not looked at since the last change
    private readonly byte[] _biomes = new byte[256];
    private uint _frozen; // sections a save still reads (one bit each): copied before their next change
    private byte[]? _networkPayload;
    private byte[]? _networkBatch;
    private uint _networkSubChunks;

    /// <summary>Active players having this chunk loaded and watching its block updates.</summary>
    public HashSet<BedrockConnection> Viewers { get; } = [];

    public Chunk(int x, int z)
    {
        X = x;
        Z = z;
    }

    public int X { get; }
    public int Z { get; }

    /// <summary>Changed since the last save.</summary>
    public bool Dirty { get; set; }

    // Saves whose file is not written yet: until then the chunk must stay in memory, its file is out of date.
    private int _saves;
    internal bool Saving => Volatile.Read(ref _saves) != 0;
    internal void SaveStarted() => Interlocked.Increment(ref _saves);
    internal void SaveEnded() => Interlocked.Decrement(ref _saves);

    /// <summary>Block entities by packed local block pos.</summary>
    public Dictionary<long, BlockEntity> BlockEntities { get; } = [];

    public BlockEntity? GetBlockEntity(int x, int y, int z) => BlockEntities.GetValueOrDefault(BlockPos.Pack(x, y, z));

    public void SetBlockEntity(int x, int y, int z, BlockEntity? entity)
    {
        var key = BlockPos.Pack(x, y, z);
        if (entity is null)
            BlockEntities.Remove(key);
        else
            BlockEntities[key] = entity;
        if (entity?.Id == "Hopper")
            _hoppers.Add(key);
        else
            _hoppers.Remove(key);
        if (entity?.Id is "Beacon" or "Campfire" or "Conduit")
            _machines.Add(key);
        else
            _machines.Remove(key);
        if (entity?.Id is "MobSpawner" or "TrialSpawner" or "Vault")
            _spawners.Add(key);
        else
            _spawners.Remove(key);
        _networkPayload = null;
        _networkBatch = null; // else who comes later still gets the old text of a sign, the old item of a frame
        Dirty = true;
    }

    // Blocks with a water source in the same place (fences, stairs, chests under water...), by packed local position.
    private HashSet<long>? _water;

    /// <summary>Hoppers of this chunk: the tick looks only at them.</summary>
    internal IEnumerable<long> Hoppers => _hoppers;
    internal bool HasHoppers => _hoppers.Count > 0;
    private readonly HashSet<long> _hoppers = [];

    /// <summary>Beacons, campfires and conduits of this chunk (see BedrokiaServer.TickMachines).</summary>
    internal HashSet<long> Machines => _machines;
    private readonly HashSet<long> _machines = [];
    /// <summary>Spawners and vaults of this chunk (they work while a player is near).</summary>
    internal IReadOnlyCollection<long> Spawners => _spawners;
    private readonly HashSet<long> _spawners = [];

    public bool IsWaterlogged(int x, int y, int z) => _water is not null && _water.Contains(BlockPos.Pack(x, y, z));

    public void SetWaterlogged(int x, int y, int z, bool water)
    {
        if (y is < MinY or > MaxY || !(water ? (_water ??= []).Add(BlockPos.Pack(x, y, z)) : _water?.Remove(BlockPos.Pack(x, y, z)) == true))
            return;
        _subChunkCache[(y - MinY) >> 4] = null;
        _networkPayload = null;
        _networkBatch = null;
        Dirty = true;
    }

    private static int Index(int x, int y, int z) => (x << 8) | (z << 4) | (y & 15);

    /// <param name="x">0..15</param>
    /// <param name="y">-64..319</param>
    /// <param name="z">0..15</param>
    public BlockType GetBlock(int x, int y, int z)
    {
        if (y is < MinY or > MaxY)
            return Blocks.Air;
        var section = _sections[(y - MinY) >> 4];
        return section is null ? Blocks.Air : Blocks.ById(section[Index(x, y, z)]);
    }

    /// <summary>True when section <paramref name="index"/> (0 = the bottom one) holds nothing but air.</summary>
    internal bool SectionEmpty(int index) => _sections[index] is null;

    /// <summary>True when a block of section <paramref name="index"/> gives light (<paramref name="light"/>: light level by block id).</summary>
    internal bool HasLight(int index, byte[] light)
    {
        if (_lit[index] is { } known)
            return known;
        var lit = false;
        if (_sections[index] is { } section)
            foreach (var id in section)
                if (light[id] > 0)
                {
                    lit = true;
                    break;
                }
        _lit[index] = lit;
        return lit;
    }

    /// <summary>
    /// The highest non-air block of column (x, z) at or below <paramref name="below"/> and its height; air when none.
    /// Empty sections are skipped whole: cheap enough to draw a map.
    /// </summary>
    public (BlockType Block, int Y) TopBlock(int x, int z, int below = MaxY)
    {
        for (var s = Math.Min(Sections - 1, (Math.Min(below, MaxY) - MinY) >> 4); s >= 0; s--)
        {
            if (_sections[s] is not { } section)
                continue;
            var top = Math.Min(15, Math.Min(below, MaxY) - MinY - s * 16);
            for (var ly = top; ly >= 0; ly--)
                if (section[(x << 8) | (z << 4) | ly] is var id and not 0)
                    return (Blocks.ById(id), MinY + s * 16 + ly);
        }
        return (Blocks.Air, MinY);
    }

    public void SetBlock(int x, int y, int z, BlockType block)
    {
        if (y is < MinY or > MaxY)
            return;
        var sectionIdx = (y - MinY) >> 4;
        ref var section = ref _sections[sectionIdx];
        if (section is null)
        {
            if (block.IsAir)
                return;
            section = new ushort[4096];
        }
        else if ((_frozen & (1u << sectionIdx)) != 0)
            section = (ushort[])section.Clone();
        _frozen &= ~(1u << sectionIdx);
        section[Index(x, y, z)] = block.Id;
        _lit[sectionIdx] = null;
        _subChunkCache[sectionIdx] = null;
        _networkPayload = null;
        _networkBatch = null;
        Dirty = true;
    }

    public byte GetBiome(int x, int z) => _biomes[(x << 4) | z];

    public void SetBiome(int x, int z, byte biome)
    {
        _biomes[(x << 4) | z] = biome;
        _networkPayload = null;
        _networkBatch = null;
        Dirty = true;
    }

    /// <summary>Highest y with a non-air block in column (x, z), or <see cref="MinY"/> - 1.</summary>
    public int Height(int x, int z)
    {
        for (var y = MaxY; y >= MinY; y--)
            if (!GetBlock(x, y, z).IsAir)
                return y;
        return MinY - 1;
    }

    /// <summary>LevelChunk payload (cached until the chunk changes) and the number of sub-chunks it carries.</summary>
    /// <param name="nether">The Nether only sends y 0..127: sections 4..11, with sub-chunk indices from 0.</param>
    public (uint SubChunkCount, byte[] Payload) NetworkPayload(bool nether = false)
    {
        if (_networkPayload is not null)
            return (_networkSubChunks, _networkPayload);

        int first = nether ? -MinY >> 4 : 0, sections = nether ? 8 : Sections;
        var count = sections;
        while (count > 1 && IsEmpty(_sections[first + count - 1]))
            count--;

        var writer = new BedrockWriter(16 * 1024);
        for (var s = 0; s < count; s++)
        {
            var secIdx = first + s;
            var section = _sections[secIdx];
            if (section is null || IsEmpty(section))
            {
                // Empty section: 0 bits, one value: air. Its network id is a hash, not 0.
                writer.Byte(9).Byte(1).Byte(unchecked((byte)((nether ? 0 : MinY >> 4) + s)));
                writer.Byte(1);
                writer.VarInt32(unchecked((int)Blocks.Air.NetworkId));
            }
            else
            {
                if (_subChunkCache[secIdx] is { } cachedSec)
                {
                    writer.Bytes(cachedSec);
                }
                else
                {
                    var secWriter = new BedrockWriter(2048);
                    var water = WaterIn(secIdx);
                    secWriter.Byte(9).Byte(water is null ? (byte)1 : (byte)2).Byte(unchecked((byte)((nether ? 0 : MinY >> 4) + s)));
                    WriteStorage(secWriter, section, id => unchecked((int)Blocks.ById(id).NetworkId));
                    if (water is not null) // second layer
                        WriteStorage(secWriter, water, id => unchecked((int)Blocks.ById(id).NetworkId));
                    var secBytes = secWriter.ToArray();
                    _subChunkCache[secIdx] = secBytes;
                    writer.Bytes(secBytes);
                }
            }
        }

        var uniformBiome = true;
        var firstBiome = _biomes[0];
        for (var i = 1; i < 256; i++)
        {
            if (_biomes[i] != firstBiome)
            {
                uniformBiome = false;
                break;
            }
        }

        if (uniformBiome)
        {
            // 0 bits: single biome value, no 4096 array allocation
            writer.Byte(1);
            writer.VarInt32(firstBiome);
        }
        else
        {
            var biomes = new ushort[4096];
            for (var i = 0; i < 4096; i++)
                biomes[i] = _biomes[i >> 4]; // index (x<<8)|(z<<4)|y → column (x<<4)|z
            WriteStorage(writer, biomes, id => id);
        }

        for (var s = 1; s < sections; s++)
            writer.Byte(0xFF); // same biomes as the section below
        writer.Byte(0); // border blocks
        foreach (var (packedKey, entity) in BlockEntities)
        {
            if (entity.Hidden)
                continue;
            var (bx, by, bz) = BlockPos.Unpack(packedKey);
            writer.Bytes(Nbt.Write(entity.NetworkNbt(X * 16 + bx, by, Z * 16 + bz), network: true));
        }

        _networkSubChunks = (uint)count;
        _networkPayload = writer.ToArray();
        return (_networkSubChunks, _networkPayload);
    }

    private ushort[]? WaterIn(int section)
    {
        if (_water is null || _water.Count == 0)
            return null;
        ushort[]? layer = null;
        foreach (var packed in _water)
        {
            var (x, y, z) = BlockPos.Unpack(packed);
            if ((y - MinY) >> 4 == section)
                (layer ??= new ushort[4096])[Index(x, y, z)] = Fluids.Source("water").Id;
        }
        return layer;
    }

    /// <summary>
    /// The LevelChunk packet as a compressed batch, ready to send (cached until the chunk changes): compressing is
    /// most of the cost of sending a chunk, and the result is the same for every player.
    /// </summary>
    public byte[] NetworkBatch(int dimension)
    {
        if (_networkBatch is not null)
            return _networkBatch;
        var (count, payload) = NetworkPayload(dimension == 1);
        var codec = new BatchCodec(withHeader: false);
        codec.EnableCompression(BedrockConnection.CompressionThreshold);
        return _networkBatch = codec.Encode(Packets.LevelChunk(X, Z, count, payload, dimension));
    }

    private static bool IsEmpty(ushort[]? section) => section is null || Array.TrueForAll(section, id => id == 0);

    /// <summary>Paletted storage, network form: header (bits &lt;&lt; 1 | 1), packed words, varint palette.</summary>
    private static void WriteStorage(BedrockWriter writer, ushort[] values, Func<ushort, int> toNetwork)
    {
        var palette = ArrayPool<ushort>.Shared.Rent(values.Length); // up to one entry per block
        var paletteCount = 0;
        var indices = ArrayPool<int>.Shared.Rent(values.Length);
        try
        {
            for (var i = 0; i < values.Length; i++)
            {
                var val = values[i];
                var index = -1;
                for (var p = 0; p < paletteCount; p++)
                {
                    if (palette[p] == val)
                    {
                        index = p;
                        break;
                    }
                }
                if (index < 0)
                {
                    index = paletteCount;
                    palette[paletteCount++] = val;
                }
                indices[i] = index;
            }

            if (paletteCount <= 1)
            {
                writer.Byte(1); // 0 bits: one value, no palette length
                writer.VarInt32(toNetwork(paletteCount == 1 ? palette[0] : (ushort)0));
                return;
            }

            var bitsNeeded = BitOperations.Log2((uint)(paletteCount - 1)) + 1;
            var bits = bitsNeeded switch
            {
                <= 1 => 1,
                2 => 2,
                3 => 3,
                4 => 4,
                5 => 5,
                6 => 6,
                <= 8 => 8,
                _ => 16
            };

            var perWord = 32 / bits;
            var words = (values.Length + perWord - 1) / perWord;
            writer.Byte((byte)((bits << 1) | 1));
            for (var w = 0; w < words; w++)
            {
                uint word = 0;
                var baseIdx = w * perWord;
                var limit = Math.Min(perWord, values.Length - baseIdx);
                for (var j = 0; j < limit; j++)
                    word |= (uint)indices[baseIdx + j] << (j * bits);
                writer.UInt32(word);
            }
            writer.VarInt32(paletteCount);
            for (var p = 0; p < paletteCount; p++)
                writer.VarInt32(toNetwork(palette[p]));
        }
        finally
        {
            ArrayPool<int>.Shared.Return(indices);
            ArrayPool<ushort>.Shared.Return(palette);
        }
    }

    /// <summary>Save format: "NXC1", deflate( biomes[256], sectionMask u32, per section: palette (keys) + u16 indices ).</summary>
    public byte[] Serialize() => Snapshot()();

    /// <summary>
    /// The chunk as it is now, to be encoded by the returned function on any thread, whatever changes meanwhile. Quick: the
    /// sections are not copied, <see cref="SetBlock"/> copies the ones it changes afterwards.
    /// </summary>
    internal Func<byte[]> Snapshot()
    {
        var sections = (ushort[]?[])_sections.Clone();
        var biomes = (byte[])_biomes.Clone();
        _frozen = uint.MaxValue;
        using var rest = new MemoryStream();
        using (var w = new BinaryWriter(rest))
        {
            // Block entities (absent from saves of older versions).
            w.Write(BlockEntities.Count);
            foreach (var (packedKey, entity) in BlockEntities)
            {
                var (bx, by, bz) = BlockPos.Unpack(packedKey);
                w.Write((byte)bx);
                w.Write((short)by);
                w.Write((byte)bz);
                entity.Write(w);
            }
            // Waterlogged blocks (absent from saves of older versions).
            w.Write(_water?.Count ?? 0);
            foreach (var packed in _water ?? [])
                w.Write(packed);
        }
        var tail = rest.ToArray();
        return () => Encode(biomes, sections, tail);
    }

    private static byte[] Encode(byte[] biomes, ushort[]?[] sections, byte[] tail)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw))
        {
            w.Write(biomes);
            uint mask = 0;
            for (var s = 0; s < Sections; s++)
                if (!IsEmpty(sections[s]))
                    mask |= 1u << s;
            w.Write(mask);
            for (var s = 0; s < Sections; s++)
            {
                if ((mask & (1u << s)) == 0)
                    continue;
                var section = sections[s]!;
                var palette = section.Distinct().ToList();
                w.Write((ushort)palette.Count);
                foreach (var id in palette)
                    w.Write(Blocks.ById(id).Key);
                var lookup = palette.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => (ushort)p.i);
                foreach (var id in section)
                    w.Write(lookup[id]);
            }
            w.Write(tail);
        }
        using var output = new MemoryStream();
        output.Write(SaveMagic);
        using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(raw.ToArray());
        return output.ToArray();
    }

    /// <exception cref="InvalidDataException">Corrupt or unknown format.</exception>
    public static Chunk Deserialize(int x, int z, byte[] data)
    {
        if (data.Length < 4 || !data.AsSpan(0, 4).SequenceEqual(SaveMagic))
            throw new InvalidDataException($"Not a {Core.Product.Name} chunk file.");
        var chunk = new Chunk(x, z);
        try
        {
            using var deflate = new DeflateStream(new MemoryStream(data, 4, data.Length - 4), CompressionMode.Decompress);
            using var r = new BinaryReader(deflate);
            r.ReadExactly(chunk._biomes);
            var mask = r.ReadUInt32();
            for (var s = 0; s < Sections; s++)
            {
                if ((mask & (1u << s)) == 0)
                    continue;
                var palette = new ushort[r.ReadUInt16()];
                for (var i = 0; i < palette.Length; i++)
                {
                    var key = r.ReadString();
                    palette[i] = (Blocks.ByKeyOrClosest(key) ?? Blocks.Air).Id; // ponytail: blocks that no longer exist become air
                }
                var section = new ushort[4096];
                for (var i = 0; i < 4096; i++)
                {
                    var index = r.ReadUInt16();
                    if (index >= palette.Length)
                        throw new InvalidDataException("Palette index out of range.");
                    section[i] = palette[index];
                }
                chunk._sections[s] = section;
            }
            int entities;
            try
            {
                entities = r.ReadInt32();
            }
            catch (EndOfStreamException)
            {
                entities = 0; // saved by an older version
            }
            for (var i = 0; i < entities; i++)
            {
                var (bx, by, bz) = (r.ReadByte(), r.ReadInt16(), r.ReadByte());
                chunk.SetBlockEntity(bx, by, bz, BlockEntity.Read(r));
            }
            try
            {
                for (var i = r.ReadInt32(); i > 0; i--)
                    (chunk._water ??= []).Add(r.ReadInt64());
            }
            catch (EndOfStreamException)
            {
                // Saved by an older version.
            }
            chunk.Dirty = false; // as read
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("Truncated chunk file.", e);
        }
        return chunk;
    }
}
