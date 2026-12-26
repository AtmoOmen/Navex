using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Navex.Core.Data;
using Navex.Core.Data.Flight;
using ZstdSharp;

namespace Navex.Core.Codec;

public sealed class FlightNavCodec : IFlightNavCodec
{
    private readonly record struct SliceSpec
    (
        int TargetArray,
        int TargetByteOffset,
        int Length
    );

    private readonly record struct CompressedChunk
    (
        byte[] Data,
        int    CompressedBytes,
        int    UncompressedBytes,
        int    TargetArray,
        int    TargetByteOffset
    );

    private readonly record struct ChunkEntry
    (
        long Offset,
        int  CompressedBytes,
        int  UncompressedBytes,
        int  TargetArray,
        int  TargetByteOffset
    );

    public void Write
    (
        BinaryWriter  writer,
        FlightNavData data
    )
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(data);
        EnsureLittleEndian();

        var volume = data.Volume;
        var graph  = data.Graph;

        var packedL1States = PackL1AndReorderL2(volume.L1Cells, volume.L2Bits, out var reorderedL2Bits);
        var packedNodes    = PackNodes(graph.Nodes, volume.BoundsMin, volume.BoundsMax, graph.ComponentCount);
        var packedPortals  = PackPortals(graph.Nodes, graph.Portals, volume.BoundsMin, volume.BoundsMax);
        var packedRanges   = PackSplitRanges(graph.L2SplitRanges);
        var packedSeeds    = PackSplitSeeds(graph.L2SplitSeeds);

        var specs = new List<SliceSpec>();
        AddSliceSpecs(specs, TARGET_L0_CELLS,        volume.L0Cells.Length * sizeof(int));
        AddSliceSpecs(specs, TARGET_L1_STATES,       packedL1States.Length);
        AddSliceSpecs(specs, TARGET_L2_BITS,         reorderedL2Bits.Length * sizeof(ulong));
        AddSliceSpecs(specs, TARGET_NODES,           packedNodes.Length);
        AddSliceSpecs(specs, TARGET_PORTALS,         packedPortals.Length);
        AddSliceSpecs(specs, TARGET_L0_NODE_INDEX,   graph.L0NodeLookup.Length * sizeof(int));
        AddSliceSpecs(specs, TARGET_L1_NODE_INDEX,   graph.L1NodeLookup.Length * sizeof(int));
        AddSliceSpecs(specs, TARGET_L2_SPLIT_RANGES, packedRanges.Length);
        AddSliceSpecs(specs, TARGET_L2_SPLIT_SEEDS,  packedSeeds.Length);

        var chunks      = new CompressedChunk[specs.Count];
        var concurrency = Math.Clamp(Environment.ProcessorCount, 1, 8);

        if (specs.Count > 0)
        {
            Parallel.For
            (
                0,
                specs.Count,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = concurrency
                },
                () => new Compressor(ZSTD_COMPRESSION_LEVEL),
                (i, _, compressor) =>
                {
                    var spec = specs[i];
                    var source = GetSourceBytes
                    (
                        spec.TargetArray,
                        volume.L0Cells,
                        packedL1States,
                        reorderedL2Bits,
                        packedNodes,
                        packedPortals,
                        graph.L0NodeLookup,
                        graph.L1NodeLookup,
                        packedRanges,
                        packedSeeds
                    ).Slice(spec.TargetByteOffset, spec.Length);
                    var compressed = CompressChunk(compressor, source);
                    chunks[i] = new(compressed, compressed.Length, spec.Length, spec.TargetArray, spec.TargetByteOffset);
                    return compressor;
                },
                compressor => compressor.Dispose()
            );
        }

        writer.Write(MAGIC);
        writer.Write(FORMAT_VERSION);
        writer.Write(data.Metadata.CacheKey);
        writer.Write(data.Metadata.SceneVersion);
        writer.Write(data.Metadata.CustomizationVersion);
        writer.Write(data.Metadata.BuildSignature);
        data.SceneHash.Write(writer);

        writer.Write(volume.BoundsMin.X);
        writer.Write(volume.BoundsMin.Y);
        writer.Write(volume.BoundsMin.Z);
        writer.Write(volume.LeafCellSize);
        writer.Write(volume.LeafCellHeight);
        writer.Write(volume.L0CountX);
        writer.Write(volume.L0CountY);
        writer.Write(volume.L0CountZ);
        writer.Write(graph.ComponentCount);

        writer.Write(volume.L0Cells.Length);
        writer.Write(volume.L1Cells.Length);
        writer.Write(reorderedL2Bits.Length);
        writer.Write(graph.Nodes.Length);
        writer.Write(graph.Portals.Length);
        writer.Write(graph.L0NodeLookup.Length);
        writer.Write(graph.L1NodeLookup.Length);
        writer.Write(graph.L2SplitRanges.Length);
        writer.Write(graph.L2SplitSeeds.Length);
        writer.Write(chunks.Length);

        var payloadCursor = writer.BaseStream.Position + ((long)chunks.Length * CHUNK_ENTRY_BYTES);

        foreach (var chunk in chunks)
        {
            writer.Write(payloadCursor);
            writer.Write(chunk.CompressedBytes);
            writer.Write(chunk.UncompressedBytes);
            writer.Write(chunk.TargetArray);
            writer.Write(chunk.TargetByteOffset);
            payloadCursor += chunk.CompressedBytes;
        }

        foreach (var chunk in chunks)
            writer.BaseStream.Write(chunk.Data, 0, chunk.CompressedBytes);
    }

    public FlightCacheHeader? TryReadHeader
    (
        BinaryReader reader
    ) =>
        TryReadHeaderCore(reader, out _);

    public void RewriteHeaderVersions
    (
        Stream source,
        Stream destination,
        int    newSceneVersion,
        int    newCustomizationVersion
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        EnsureLittleEndian();

        source.Seek(0, SeekOrigin.Begin);

        using var reader = new BinaryReader(source, Encoding.UTF8, true);

        if (TryReadHeaderCore(reader, out var versionFieldOffset) == null)
            throw new InvalidDataException("飞行缓存头无效，无法刷新版本字段");

        source.Seek(0, SeekOrigin.Begin);
        source.CopyTo(destination);
        destination.Seek(versionFieldOffset, SeekOrigin.Begin);

        using var writer = new BinaryWriter(destination, Encoding.UTF8, true);
        writer.Write(newSceneVersion);
        writer.Write(newCustomizationVersion);
        writer.Flush();
    }

    private static FlightCacheHeader? TryReadHeaderCore
    (
        BinaryReader reader,
        out long     versionFieldOffset
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        EnsureLittleEndian();

        versionFieldOffset = 0;

        if (reader.BaseStream.Length - reader.BaseStream.Position < sizeof(uint) + sizeof(int))
            return null;

        var magic         = reader.ReadUInt32();
        var formatVersion = reader.ReadInt32();

        if (magic         != MAGIC ||
            formatVersion != FORMAT_VERSION)
            return null;

        var cacheKey = reader.ReadString();
        versionFieldOffset = reader.BaseStream.Position;
        var sceneVersion         = reader.ReadInt32();
        var customizationVersion = reader.ReadInt32();
        var buildSignature       = reader.ReadString();
        var sceneHash            = ContentHash.Read(reader);

        return new(cacheKey, formatVersion, sceneVersion, customizationVersion, buildSignature, sceneHash);
    }

    public NavCodecReadResult<FlightNavData>? TryRead
    (
        BinaryReader      reader,
        int               expectedSceneVersion,
        int               expectedCustomizationVersion,
        string            expectedBuildSignature,
        CancellationToken cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        EnsureLittleEndian();

        var startTimestamp = Stopwatch.GetTimestamp();
        var header         = TryReadHeader(reader);

        if (header                      == null                         ||
            header.SceneVersion         != expectedSceneVersion         ||
            header.CustomizationVersion != expectedCustomizationVersion ||
            !string.Equals(header.BuildSignature, expectedBuildSignature, StringComparison.Ordinal))
            return null;

        var boundsMin      = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var leafCellSize   = reader.ReadSingle();
        var leafCellHeight = reader.ReadSingle();
        var l0CountX       = reader.ReadInt32();
        var l0CountY       = reader.ReadInt32();
        var l0CountZ       = reader.ReadInt32();
        var componentCount = reader.ReadInt32();

        var l0Len           = reader.ReadInt32();
        var l1Len           = reader.ReadInt32();
        var l2Len           = reader.ReadInt32();
        var nodeLen         = reader.ReadInt32();
        var portalLen       = reader.ReadInt32();
        var l0LookupLen     = reader.ReadInt32();
        var l1LookupLen     = reader.ReadInt32();
        var l2SplitRangeLen = reader.ReadInt32();
        var l2SplitSeedLen  = reader.ReadInt32();
        var chunkCount      = reader.ReadInt32();

        if (l0CountX   <= 0 ||
            l0CountY   <= 0 ||
            l0CountZ   <= 0 ||
            chunkCount < 0)
            return null;

        var entries         = new ChunkEntry[chunkCount];
        var compressedTotal = 0L;
        var rawTotal        = 0L;

        for (var i = 0; i < chunkCount; ++i)
        {
            var entry = new ChunkEntry
            (
                reader.ReadInt64(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32()
            );
            entries[i]      =  entry;
            compressedTotal += entry.CompressedBytes;
            rawTotal        += entry.UncompressedBytes;
        }

        var l0Cells = l0Len > 0 ?
                          GC.AllocateUninitializedArray<int>(l0Len) :
                          [];
        var l2Bits = l2Len > 0 ?
                         GC.AllocateUninitializedArray<ulong>(l2Len) :
                         [];
        var l0NodeLookup = l0LookupLen > 0 ?
                               GC.AllocateUninitializedArray<int>(l0LookupLen) :
                               [];
        var l1NodeLookup = l1LookupLen > 0 ?
                               GC.AllocateUninitializedArray<int>(l1LookupLen) :
                               [];

        var packedL1Len = l1Len > 0 ?
                              (l1Len + 3) >> 2 :
                              0;
        var packedNodesLen = nodeLen > 0 ?
                                 MeasurePackedNodesBytes(nodeLen, componentCount) :
                                 0;
        var packedPortalsLen = portalLen > 0 ?
                                   MeasurePackedPortalsBytes(portalLen) :
                                   0;
        var packedRangesLen = l2SplitRangeLen > 0 ?
                                  l2SplitRangeLen * sizeof(ushort) :
                                  0;
        var packedSeedsLen = l2SplitSeedLen > 0 ?
                                 l2SplitSeedLen * (sizeof(ushort) + sizeof(uint)) :
                                 0;

        var packedL1States = packedL1Len > 0 ?
                                 ArrayPool<byte>.Shared.Rent(packedL1Len) :
                                 [];
        var packedNodes = packedNodesLen > 0 ?
                              ArrayPool<byte>.Shared.Rent(packedNodesLen) :
                              [];
        var packedPortals = packedPortalsLen > 0 ?
                                ArrayPool<byte>.Shared.Rent(packedPortalsLen) :
                                [];
        var packedRanges = packedRangesLen > 0 ?
                               ArrayPool<byte>.Shared.Rent(packedRangesLen) :
                               [];
        var packedSeeds = packedSeedsLen > 0 ?
                              ArrayPool<byte>.Shared.Rent(packedSeedsLen) :
                              [];

        try
        {
            var concurrency = Math.Clamp(Environment.ProcessorCount - 1, 1, 16);

            if (chunkCount > 0)
            {
                var source         = reader.BaseStream;
                var blockStart     = entries[0].Offset;
                var blockLength    = checked((int)compressedTotal);
                var compressedPool = ArrayPool<byte>.Shared.Rent(blockLength);

                try
                {
                    source.Position = blockStart;
                    source.ReadExactly(compressedPool.AsSpan(0, blockLength));

                    Parallel.For
                    (
                        0,
                        chunkCount,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = concurrency,
                            CancellationToken      = cancel
                        },
                        () => new Decompressor(),
                        (i, _, decompressor) =>
                        {
                            var entry       = entries[i];
                            var localOffset = checked((int)(entry.Offset - blockStart));
                            var src         = compressedPool.AsSpan(localOffset, entry.CompressedBytes);
                            var dst = GetTargetBytes
                            (
                                entry.TargetArray,
                                l0Cells,
                                packedL1States,
                                l2Bits,
                                packedNodes,
                                packedPortals,
                                l0NodeLookup,
                                l1NodeLookup,
                                packedRanges,
                                packedSeeds
                            ).Slice(entry.TargetByteOffset, entry.UncompressedBytes);
                            DecompressChunk(decompressor, src, dst);
                            return decompressor;
                        },
                        decompressor => decompressor.Dispose()
                    );
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(compressedPool);
                }
            }

            cancel.ThrowIfCancellationRequested();

            int[]                    l1Cells = [];
            FlightNode[]             nodes   = [];
            FlightGraph.SplitRange[] ranges  = [];
            FlightGraph.SplitSeed[]  seeds   = [];
            var volumeBoundsMax = new Vector3
            (
                boundsMin.X + (l0CountX * FlightVolume.REGION_VOXEL_DIM * leafCellSize),
                boundsMin.Y + (l0CountY * FlightVolume.REGION_VOXEL_DIM * leafCellHeight),
                boundsMin.Z + (l0CountZ * FlightVolume.REGION_VOXEL_DIM * leafCellSize)
            );

            Parallel.Invoke
            (
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(concurrency, 4),
                    CancellationToken      = cancel
                },
                () => l1Cells = UnpackL1States(packedL1States, l1Len),
                () => nodes   = UnpackNodes(packedNodes, nodeLen, boundsMin, volumeBoundsMax, componentCount),
                () => ranges  = UnpackSplitRanges(packedRanges, l2SplitRangeLen),
                () => seeds   = UnpackSplitSeeds(packedSeeds, l2SplitSeedLen)
            );

            var volume  = new FlightVolume(boundsMin, leafCellSize, leafCellHeight, l0CountX, l0CountY, l0CountZ, l0Cells, l1Cells, l2Bits);
            var portals = UnpackPortals(packedPortals, nodes, portalLen, volume.BoundsMin, volume.BoundsMax, concurrency, cancel);

            var graph    = new FlightGraph(nodes, portals, l0NodeLookup, l1NodeLookup, ranges, seeds, componentCount);
            var metadata = new NavDataMetadata(header.CacheKey, header.FormatVersion, header.SceneVersion, header.CustomizationVersion, header.BuildSignature);
            var flight   = new FlightNavData(metadata, volume, graph, header.SceneHash);
            var duration = Stopwatch.GetElapsedTime(startTimestamp);
            return new(flight, compressedTotal, rawTotal, duration);
        }
        finally
        {
            if (packedL1Len > 0)
                ArrayPool<byte>.Shared.Return(packedL1States);

            if (packedNodesLen > 0)
                ArrayPool<byte>.Shared.Return(packedNodes);

            if (packedPortalsLen > 0)
                ArrayPool<byte>.Shared.Return(packedPortals);

            if (packedRangesLen > 0)
                ArrayPool<byte>.Shared.Return(packedRanges);

            if (packedSeedsLen > 0)
                ArrayPool<byte>.Shared.Return(packedSeeds);
        }
    }

    private static byte[] PackL1AndReorderL2
    (
        int[]       l1Cells,
        ulong[]     l2Bits,
        out ulong[] reorderedL2Bits
    )
    {
        var l1Len = l1Cells.Length;

        if (l1Len == 0)
        {
            reorderedL2Bits = [];
            return [];
        }

        var brickCount = 0;

        for (var i = 0; i < l1Len; ++i)
        {
            if (l1Cells[i] > 0)
                brickCount++;
        }

        var states = new byte[(l1Len + 3) >> 2];
        reorderedL2Bits = brickCount > 0 ?
                              GC.AllocateUninitializedArray<ulong>(brickCount * FlightVolume.LEAF_WORDS_PER_BRICK) :
                              [];

        var nextBrick = 0;

        for (var i = 0; i < l1Len; ++i)
        {
            var  val = l1Cells[i];
            byte code;

            switch (val)
            {
                case FlightVolume.CELL_EMPTY:
                    code = L1_STATE_EMPTY;
                    break;

                case FlightVolume.CELL_SOLID:
                    code = L1_STATE_SOLID;
                    break;

                default:
                    code = L1_STATE_BRICK;
                    var srcBase = (val - 1)   * FlightVolume.LEAF_WORDS_PER_BRICK;
                    var dstBase = nextBrick++ * FlightVolume.LEAF_WORDS_PER_BRICK;
                    l2Bits.AsSpan(srcBase, FlightVolume.LEAF_WORDS_PER_BRICK).CopyTo(reorderedL2Bits.AsSpan(dstBase, FlightVolume.LEAF_WORDS_PER_BRICK));
                    break;
            }

            states[i >> 2] |= (byte)(code << ((i & 3) * 2));
        }

        return states;
    }

    private static int[] UnpackL1States
    (
        byte[] states,
        int    l1Len
    )
    {
        if (l1Len == 0)
            return [];

        var l1Cells   = GC.AllocateUninitializedArray<int>(l1Len);
        var nextBrick = 1;

        for (var i = 0; i < l1Len; ++i)
        {
            var code = (states[i >> 2] >> ((i & 3) * 2)) & 0x3;

            l1Cells[i] = code switch
            {
                L1_STATE_EMPTY => FlightVolume.CELL_EMPTY,
                L1_STATE_SOLID => FlightVolume.CELL_SOLID,
                _              => nextBrick++
            };
        }

        return l1Cells;
    }

    private static int GetComponentIdWidth
    (
        int componentCount
    )
    {
        if (componentCount <= byte.MaxValue + 1)
            return sizeof(byte);

        return componentCount <= ushort.MaxValue + 1 ?
                   sizeof(ushort) :
                   sizeof(int);
    }

    private static int MeasurePackedNodesBytes
    (
        int nodeCount,
        int componentCount
    ) =>
        nodeCount * (sizeof(uint) + (3 * sizeof(ushort)) + sizeof(ushort) + GetComponentIdWidth(componentCount));

    private static byte[] PackNodes
    (
        FlightNode[] nodes,
        Vector3      boundsMin,
        Vector3      boundsMax,
        int          componentCount
    )
    {
        var count = nodes.Length;

        if (count == 0)
            return [];

        var compWidth = GetComponentIdWidth(componentCount);
        var buffer    = GC.AllocateUninitializedArray<byte>(MeasurePackedNodesBytes(count, componentCount));
        var dst       = buffer.AsSpan();
        var offset    = 0;

        var l0Deltas = MemoryMarshal.Cast<byte, uint>(dst.Slice(offset, count * sizeof(uint)));
        offset += count * sizeof(uint);
        var cxSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var cySpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var czSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var portalCounts = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);

        var scaleX = boundsMax.X > boundsMin.X ?
                         ushort.MaxValue / (boundsMax.X - boundsMin.X) :
                         0f;
        var scaleY = boundsMax.Y > boundsMin.Y ?
                         ushort.MaxValue / (boundsMax.Y - boundsMin.Y) :
                         0f;
        var scaleZ = boundsMax.Z > boundsMin.Z ?
                         ushort.MaxValue / (boundsMax.Z - boundsMin.Z) :
                         0f;
        var prevL0 = 0;

        for (var i = 0; i < count; ++i)
        {
            ref readonly var node = ref nodes[i];
            l0Deltas[i]     = ZigZagEncode(node.L0Index - prevL0);
            prevL0          = node.L0Index;
            cxSpan[i]       = QuantizeCoord(node.Center.X, boundsMin.X, scaleX);
            cySpan[i]       = QuantizeCoord(node.Center.Y, boundsMin.Y, scaleY);
            czSpan[i]       = QuantizeCoord(node.Center.Z, boundsMin.Z, scaleZ);
            portalCounts[i] = checked((ushort)node.PortalCount);
        }

        switch (compWidth)
        {
            case sizeof(byte):
            {
                var compSpan = dst.Slice(offset, count);

                for (var i = 0; i < count; ++i)
                    compSpan[i] = (byte)nodes[i].ComponentId;

                break;
            }

            case sizeof(ushort):
            {
                var compSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));

                for (var i = 0; i < count; ++i)
                    compSpan[i] = (ushort)nodes[i].ComponentId;

                break;
            }

            default:
            {
                var compSpan = MemoryMarshal.Cast<byte, int>(dst.Slice(offset, count * sizeof(int)));

                for (var i = 0; i < count; ++i)
                    compSpan[i] = nodes[i].ComponentId;

                break;
            }
        }

        return buffer;
    }

    private static FlightNode[] UnpackNodes
    (
        byte[]  buffer,
        int     count,
        Vector3 boundsMin,
        Vector3 boundsMax,
        int     componentCount
    )
    {
        if (count == 0)
            return [];

        var compWidth = GetComponentIdWidth(componentCount);
        var src       = buffer.AsSpan();
        var offset    = 0;

        var l0Deltas = MemoryMarshal.Cast<byte, uint>(src.Slice(offset, count * sizeof(uint)));
        offset += count * sizeof(uint);
        var cxSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var cySpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var czSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var portalCounts = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);

        var stepX = (boundsMax.X - boundsMin.X) / ushort.MaxValue;
        var stepY = (boundsMax.Y - boundsMin.Y) / ushort.MaxValue;
        var stepZ = (boundsMax.Z - boundsMin.Z) / ushort.MaxValue;

        var nodes       = GC.AllocateUninitializedArray<FlightNode>(count);
        var l0Index     = 0;
        var portalStart = 0;

        switch (compWidth)
        {
            case sizeof(byte):
            {
                var compSpan = src.Slice(offset, count);

                for (var i = 0; i < count; ++i)
                {
                    l0Index += ZigZagDecode(l0Deltas[i]);
                    var center = new Vector3(boundsMin.X + (cxSpan[i] * stepX), boundsMin.Y + (cySpan[i] * stepY), boundsMin.Z + (czSpan[i] * stepZ));
                    var pCount = portalCounts[i];
                    nodes[i]    =  new(l0Index, center, compSpan[i], portalStart, pCount);
                    portalStart += pCount;
                }

                break;
            }

            case sizeof(ushort):
            {
                var compSpan = MemoryMarshal.Cast<byte, ushort>(src.Slice(offset, count * sizeof(ushort)));

                for (var i = 0; i < count; ++i)
                {
                    l0Index += ZigZagDecode(l0Deltas[i]);
                    var center = new Vector3(boundsMin.X + (cxSpan[i] * stepX), boundsMin.Y + (cySpan[i] * stepY), boundsMin.Z + (czSpan[i] * stepZ));
                    var pCount = portalCounts[i];
                    nodes[i]    =  new(l0Index, center, compSpan[i], portalStart, pCount);
                    portalStart += pCount;
                }

                break;
            }

            default:
            {
                var compSpan = MemoryMarshal.Cast<byte, int>(src.Slice(offset, count * sizeof(int)));

                for (var i = 0; i < count; ++i)
                {
                    l0Index += ZigZagDecode(l0Deltas[i]);
                    var center = new Vector3(boundsMin.X + (cxSpan[i] * stepX), boundsMin.Y + (cySpan[i] * stepY), boundsMin.Z + (czSpan[i] * stepZ));
                    var pCount = portalCounts[i];
                    nodes[i]    =  new(l0Index, center, compSpan[i], portalStart, pCount);
                    portalStart += pCount;
                }

                break;
            }
        }

        return nodes;
    }

    private static int MeasurePackedPortalsBytes
    (
        int portalCount
    ) =>
        portalCount * (sizeof(uint) + (3 * sizeof(ushort)));

    private static byte[] PackPortals
    (
        FlightNode[]   nodes,
        FlightPortal[] portals,
        Vector3        boundsMin,
        Vector3        boundsMax
    )
    {
        var count = portals.Length;

        if (count == 0)
            return [];

        var buffer = GC.AllocateUninitializedArray<byte>(MeasurePackedPortalsBytes(count));
        var dst    = buffer.AsSpan();
        var offset = 0;

        var targetDeltas = MemoryMarshal.Cast<byte, uint>(dst.Slice(offset, count * sizeof(uint)));
        offset += count * sizeof(uint);
        var pxSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var pySpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));
        offset += count * sizeof(ushort);
        var pzSpan = MemoryMarshal.Cast<byte, ushort>(dst.Slice(offset, count * sizeof(ushort)));

        var scaleX = boundsMax.X > boundsMin.X ?
                         ushort.MaxValue / (boundsMax.X - boundsMin.X) :
                         0f;
        var scaleY = boundsMax.Y > boundsMin.Y ?
                         ushort.MaxValue / (boundsMax.Y - boundsMin.Y) :
                         0f;
        var scaleZ = boundsMax.Z > boundsMin.Z ?
                         ushort.MaxValue / (boundsMax.Z - boundsMin.Z) :
                         0f;

        for (var nodeIdx = 0; nodeIdx < nodes.Length; ++nodeIdx)
        {
            ref readonly var node = ref nodes[nodeIdx];
            var              end  = node.PortalStart + node.PortalCount;

            for (var p = node.PortalStart; p < end; ++p)
            {
                ref readonly var portal = ref portals[p];
                targetDeltas[p] = ZigZagEncode(portal.TargetNodeIndex - nodeIdx);
                pxSpan[p]       = QuantizeCoord(portal.PortalPoint.X, boundsMin.X, scaleX);
                pySpan[p]       = QuantizeCoord(portal.PortalPoint.Y, boundsMin.Y, scaleY);
                pzSpan[p]       = QuantizeCoord(portal.PortalPoint.Z, boundsMin.Z, scaleZ);
            }
        }

        return buffer;
    }

    private static FlightPortal[] UnpackPortals
    (
        byte[]            buffer,
        FlightNode[]      nodes,
        int               count,
        Vector3           boundsMin,
        Vector3           boundsMax,
        int               concurrency,
        CancellationToken cancel
    )
    {
        if (count == 0)
            return [];

        var stepX   = (boundsMax.X - boundsMin.X) / ushort.MaxValue;
        var stepY   = (boundsMax.Y - boundsMin.Y) / ushort.MaxValue;
        var stepZ   = (boundsMax.Z - boundsMin.Z) / ushort.MaxValue;
        var portals = GC.AllocateUninitializedArray<FlightPortal>(count);

        const int TARGET_OFFSET = 0;
        var       pxOffset      = count * sizeof(uint);
        var       pyOffset      = pxOffset + (count * sizeof(ushort));
        var       pzOffset      = pyOffset + (count * sizeof(ushort));

        const int NODES_PER_BATCH = 2048;
        var       batchCount      = (nodes.Length + NODES_PER_BATCH - 1) / NODES_PER_BATCH;

        if (batchCount  <= 1 ||
            concurrency <= 1)
        {
            UnpackPortalRange(buffer, nodes, portals, 0, nodes.Length, count, TARGET_OFFSET, pxOffset, pyOffset, pzOffset, boundsMin, stepX, stepY, stepZ);
            return portals;
        }

        Parallel.For
        (
            0,
            batchCount,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = concurrency,
                CancellationToken      = cancel
            },
            batchIdx =>
            {
                var startNode = batchIdx * NODES_PER_BATCH;
                var endNode   = Math.Min(startNode + NODES_PER_BATCH, nodes.Length);
                UnpackPortalRange(buffer, nodes, portals, startNode, endNode, count, TARGET_OFFSET, pxOffset, pyOffset, pzOffset, boundsMin, stepX, stepY, stepZ);
            }
        );

        return portals;
    }

    private static void UnpackPortalRange
    (
        byte[]         buffer,
        FlightNode[]   nodes,
        FlightPortal[] portals,
        int            startNode,
        int            endNode,
        int            count,
        int            targetOffset,
        int            pxOffset,
        int            pyOffset,
        int            pzOffset,
        Vector3        boundsMin,
        float          stepX,
        float          stepY,
        float          stepZ
    )
    {
        var src          = buffer.AsSpan();
        var targetDeltas = MemoryMarshal.Cast<byte, uint>(src.Slice(targetOffset, count * sizeof(uint)));
        var pxSpan       = MemoryMarshal.Cast<byte, ushort>(src.Slice(pxOffset,   count * sizeof(ushort)));
        var pySpan       = MemoryMarshal.Cast<byte, ushort>(src.Slice(pyOffset,   count * sizeof(ushort)));
        var pzSpan       = MemoryMarshal.Cast<byte, ushort>(src.Slice(pzOffset,   count * sizeof(ushort)));

        for (var nodeIdx = startNode; nodeIdx < endNode; ++nodeIdx)
        {
            ref readonly var node   = ref nodes[nodeIdx];
            var              center = node.Center;
            var              end    = node.PortalStart + node.PortalCount;

            for (var p = node.PortalStart; p < end; ++p)
            {
                var target = nodeIdx + ZigZagDecode(targetDeltas[p]);
                var point  = new Vector3(boundsMin.X + (pxSpan[p] * stepX), boundsMin.Y + (pySpan[p] * stepY), boundsMin.Z + (pzSpan[p] * stepZ));
                var cost   = Vector3.Distance(center, nodes[target].Center);
                portals[p] = new(target, point, cost);
            }
        }
    }

    private static byte[] PackSplitRanges
    (
        FlightGraph.SplitRange[] ranges
    )
    {
        var count = ranges.Length;

        if (count == 0)
            return [];

        var buffer = GC.AllocateUninitializedArray<byte>(count * sizeof(ushort));
        var dst    = MemoryMarshal.Cast<byte, ushort>(buffer.AsSpan());

        for (var i = 0; i < count; ++i)
            dst[i] = checked((ushort)ranges[i].Count);

        return buffer;
    }

    private static FlightGraph.SplitRange[] UnpackSplitRanges
    (
        byte[] buffer,
        int    count
    )
    {
        if (count == 0)
            return [];

        var src    = MemoryMarshal.Cast<byte, ushort>(buffer.AsSpan(0, count * sizeof(ushort)));
        var result = GC.AllocateUninitializedArray<FlightGraph.SplitRange>(count);
        var start  = 0;

        for (var i = 0; i < count; ++i)
        {
            var c = src[i];
            result[i] =  new(start, c);
            start     += c;
        }

        return result;
    }

    private static byte[] PackSplitSeeds
    (
        FlightGraph.SplitSeed[] seeds
    )
    {
        var count = seeds.Length;

        if (count == 0)
            return [];

        var buffer    = GC.AllocateUninitializedArray<byte>(count * (sizeof(ushort) + sizeof(uint)));
        var dst       = buffer.AsSpan();
        var locals    = MemoryMarshal.Cast<byte, ushort>(dst[..(count * sizeof(ushort))]);
        var nodeDelta = MemoryMarshal.Cast<byte, uint>(dst.Slice(count * sizeof(ushort), count * sizeof(uint)));
        var prevNode  = 0;

        for (var i = 0; i < count; ++i)
        {
            ref readonly var seed = ref seeds[i];
            locals[i]    = (ushort)seed.LocalVoxelIndex;
            nodeDelta[i] = ZigZagEncode(seed.NodeIndex - prevNode);
            prevNode     = seed.NodeIndex;
        }

        return buffer;
    }

    private static FlightGraph.SplitSeed[] UnpackSplitSeeds
    (
        byte[] buffer,
        int    count
    )
    {
        if (count == 0)
            return [];

        var src       = buffer.AsSpan();
        var locals    = MemoryMarshal.Cast<byte, ushort>(src[..(count * sizeof(ushort))]);
        var nodeDelta = MemoryMarshal.Cast<byte, uint>(src.Slice(count * sizeof(ushort), count * sizeof(uint)));
        var result    = GC.AllocateUninitializedArray<FlightGraph.SplitSeed>(count);
        var nodeIdx   = 0;

        for (var i = 0; i < count; ++i)
        {
            nodeIdx   += ZigZagDecode(nodeDelta[i]);
            result[i] =  new(locals[i], nodeIdx);
        }

        return result;
    }

    private static ushort QuantizeCoord
    (
        float value,
        float min,
        float scale
    ) =>
        (ushort)Math.Clamp((int)MathF.Round((value - min) * scale), 0, ushort.MaxValue);

    private static uint ZigZagEncode
    (
        int value
    ) =>
        (uint)((value << 1) ^ (value >> 31));

    private static int ZigZagDecode
    (
        uint value
    ) =>
        (int)((value >> 1) ^ -(int)(value & 1u));

    private static void AddSliceSpecs
    (
        List<SliceSpec> specs,
        int             targetArray,
        int             totalBytes
    )
    {
        var offset = 0;

        while (offset < totalBytes)
        {
            var length = Math.Min(CHUNK_RAW_BYTES, totalBytes - offset);
            specs.Add(new(targetArray, offset, length));
            offset += length;
        }
    }

    private static ReadOnlySpan<byte> GetSourceBytes
    (
        int     targetArray,
        int[]   l0Cells,
        byte[]  packedL1States,
        ulong[] l2Bits,
        byte[]  packedNodes,
        byte[]  packedPortals,
        int[]   l0NodeLookup,
        int[]   l1NodeLookup,
        byte[]  packedRanges,
        byte[]  packedSeeds
    ) =>
        targetArray switch
        {
            TARGET_L0_CELLS        => MemoryMarshal.AsBytes(l0Cells.AsSpan()),
            TARGET_L1_STATES       => packedL1States,
            TARGET_L2_BITS         => MemoryMarshal.AsBytes(l2Bits.AsSpan()),
            TARGET_NODES           => packedNodes,
            TARGET_PORTALS         => packedPortals,
            TARGET_L0_NODE_INDEX   => MemoryMarshal.AsBytes(l0NodeLookup.AsSpan()),
            TARGET_L1_NODE_INDEX   => MemoryMarshal.AsBytes(l1NodeLookup.AsSpan()),
            TARGET_L2_SPLIT_RANGES => packedRanges,
            TARGET_L2_SPLIT_SEEDS  => packedSeeds,
            _                      => throw new ArgumentOutOfRangeException(nameof(targetArray))
        };

    private static Span<byte> GetTargetBytes
    (
        int     targetArray,
        int[]   l0Cells,
        byte[]  packedL1States,
        ulong[] l2Bits,
        byte[]  packedNodes,
        byte[]  packedPortals,
        int[]   l0NodeLookup,
        int[]   l1NodeLookup,
        byte[]  packedRanges,
        byte[]  packedSeeds
    ) =>
        targetArray switch
        {
            TARGET_L0_CELLS        => MemoryMarshal.AsBytes(l0Cells.AsSpan()),
            TARGET_L1_STATES       => packedL1States,
            TARGET_L2_BITS         => MemoryMarshal.AsBytes(l2Bits.AsSpan()),
            TARGET_NODES           => packedNodes,
            TARGET_PORTALS         => packedPortals,
            TARGET_L0_NODE_INDEX   => MemoryMarshal.AsBytes(l0NodeLookup.AsSpan()),
            TARGET_L1_NODE_INDEX   => MemoryMarshal.AsBytes(l1NodeLookup.AsSpan()),
            TARGET_L2_SPLIT_RANGES => packedRanges,
            TARGET_L2_SPLIT_SEEDS  => packedSeeds,
            _                      => throw new ArgumentOutOfRangeException(nameof(targetArray))
        };

    private static byte[] CompressChunk
    (
        Compressor         compressor,
        ReadOnlySpan<byte> input
    )
    {
        var maxBound = Compressor.GetCompressBound(input.Length);
        var rented   = ArrayPool<byte>.Shared.Rent(maxBound);

        try
        {
            var written = compressor.Wrap(input, rented);
            var result  = GC.AllocateUninitializedArray<byte>(written);
            Buffer.BlockCopy(rented, 0, result, 0, written);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void DecompressChunk
    (
        Decompressor       decompressor,
        ReadOnlySpan<byte> compressed,
        Span<byte>         destination
    )
    {
        var written = decompressor.Unwrap(compressed, destination);

        if (written != destination.Length)
            throw new InvalidOperationException($"飞行缓存块解压字节数不匹配: 期望 {destination.Length}, 实际 {written}");
    }

    private static void EnsureLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("缓存格式仅支持小端架构");
    }

    #region 常量

    public const uint MAGIC = 0x4658564Eu;

    // 飞行缓存二进制格式变更时递增；旧飞行缓存文件会失效并重建
    public const int FORMAT_VERSION = 5;

    private const int ZSTD_COMPRESSION_LEVEL = 6;

    private const int CHUNK_RAW_BYTES = 512 * 1024;

    private const int CHUNK_ENTRY_BYTES = sizeof(long) + sizeof(int) + sizeof(int) + sizeof(int) + sizeof(int);

    private const int TARGET_L0_CELLS        = 0;
    private const int TARGET_L1_STATES       = 1;
    private const int TARGET_L2_BITS         = 2;
    private const int TARGET_NODES           = 3;
    private const int TARGET_PORTALS         = 4;
    private const int TARGET_L0_NODE_INDEX   = 5;
    private const int TARGET_L1_NODE_INDEX   = 6;
    private const int TARGET_L2_SPLIT_RANGES = 7;
    private const int TARGET_L2_SPLIT_SEEDS  = 8;

    private const byte L1_STATE_EMPTY = 0;
    private const byte L1_STATE_SOLID = 1;
    private const byte L1_STATE_BRICK = 2;

    #endregion
}
