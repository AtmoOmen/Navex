using System.Numerics;
using System.Runtime.InteropServices;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Extras.Jumplink;
using DotRecast.Recast;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Codec;
using Navex.Core.Data;
using Navex.Core.Extensions;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

using static DtDetour;

public sealed class GroundNavBuilder : IGroundBuilder
{
    private sealed class TileBuildResult
    (
        DtMeshData? meshData,
        int         climbDownLinks,
        int         edgeJumpLinks,
        int         upwardJumpLinks
    )
    {
        public DtMeshData? MeshData { get; } = meshData;

        public int ClimbDownLinks { get; } = climbDownLinks;

        public int EdgeJumpLinks { get; } = edgeJumpLinks;

        public int UpwardJumpLinks { get; } = upwardJumpLinks;
    }

    private sealed class ThreadScratch
    {
        public RcContext Telemetry { get; } = new();

        public RcSpanPool SpanPool { get; } = new();

        public void Reset()
        {
            Telemetry.ResetTimers();
            SpanPool.Reset();
        }
    }

    private readonly record struct LinkDedupeKey
    (
        int Kind,
        int StartX,
        int StartY,
        int StartZ,
        int EndX,
        int EndY,
        int EndZ
    );

    private readonly record struct TileGridSpec
    (
        int   TilesPerAxis,
        float TileWorldSize,
        float InvTileWorldSize,
        int   WalkableClimbVoxels,
        int   WalkableHeightVoxels,
        int   WalkableRadiusVoxels,
        float WalkableNormalThresholdSq,
        int   BorderSizeVoxels,
        float BorderSizeWorld,
        int   TileSizeXVoxels,
        int   TileSizeZVoxels
    );

    public GroundNavData Build
    (
        string                  cacheKey,
        BuildScene              scene,
        GroundBuildOptions      options,
        IBuildProgressReporter? progress = null,
        CancellationToken       cancel   = default
    )
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(options);

        var spec = CreateGridSpec(options);
        var meshParams = new DtNavMeshParams
        {
            orig       = WorldBounds.MinVector.ToRecast(),
            tileWidth  = spec.TileWorldSize,
            tileHeight = spec.TileWorldSize,
            maxTiles   = spec.TilesPerAxis * spec.TilesPerAxis,
            maxPolys   = 1 << DT_POLY_BITS
        };

        var navMesh = new DtNavMesh();
        navMesh.Init(meshParams, options.PolyMaxVerts);

        var tileJobs       = BucketScene(scene, spec);
        var nonEmptyTiles  = CollectNonEmptyTiles(tileJobs);
        var totalTiles     = nonEmptyTiles.Count;
        var builtResults   = new TileBuildResult?[totalTiles];
        var completedTiles = 0;

        progress?.Report(0d);

        if (totalTiles > 0)
        {
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
                CancellationToken      = cancel
            };

            Parallel.For
            (
                0,
                totalTiles,
                parallelOptions,
                () => new ThreadScratch(),
                (index, _, scratch) =>
                {
                    var tileIndex = nonEmptyTiles[index];
                    var tileX     = tileIndex % spec.TilesPerAxis;
                    var tileZ     = tileIndex / spec.TilesPerAxis;
                    scratch.Reset();

                    builtResults[index] = BuildTile(tileX, tileZ, tileJobs[tileIndex]!, options, spec, scratch);

                    var done = Interlocked.Increment(ref completedTiles);
                    progress?.Report(done / (double)totalTiles);
                    return scratch;
                },
                static _ => { }
            );
        }
        else
        {
            progress?.Report(1d);
        }

        var totalClimbDown  = 0;
        var totalEdgeJump   = 0;
        var totalUpwardJump = 0;

        foreach (var built in builtResults)
        {
            if (built == null)
            {
                continue;
            }

            totalClimbDown  += built.ClimbDownLinks;
            totalEdgeJump   += built.EdgeJumpLinks;
            totalUpwardJump += built.UpwardJumpLinks;

            if (built.MeshData != null)
            {
                navMesh.AddTile(built.MeshData, 0, 0, out _);
            }
        }

        var metadata = new NavDataMetadata
        (
            cacheKey,
            GroundNavCodec.FORMAT_VERSION,
            options.CustomizationVersion,
            options.ComputeBuildSignature()
        );

        return new(metadata, navMesh, totalClimbDown, totalEdgeJump, totalUpwardJump);
    }

    private static TileGridSpec CreateGridSpec
    (
        GroundBuildOptions options
    )
    {
        if (!float.IsFinite(options.TileWorldSize) ||
            options.TileWorldSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.TileWorldSize, "TileWorldSize 必须是有限正数");
        }

        if (!float.IsFinite(options.CellSize)   ||
            options.CellSize <= 0f              ||
            !float.IsFinite(options.CellHeight) ||
            options.CellHeight <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "CellSize 与 CellHeight 必须是有限正数");
        }

        var tilesPerAxis         = Math.Max(1, (int)MathF.Ceiling(WorldBounds.EXTENT / options.TileWorldSize));
        var tileWorldSize        = WorldBounds.EXTENT / tilesPerAxis;
        var walkableClimbVoxels  = (int)MathF.Floor(options.AgentMaxClimb / options.CellHeight);
        var walkableHeightVoxels = (int)MathF.Ceiling(options.AgentHeight / options.CellHeight);
        var walkableRadiusVoxels = (int)MathF.Ceiling(options.AgentRadius / options.CellSize);
        var normalCos            = MathF.Cos(options.AgentMaxSlopeDeg * (MathF.PI / 180f));
        var borderSizeVoxels     = 3 + walkableRadiusVoxels;
        var borderSizeWorld      = borderSizeVoxels * options.CellSize;
        var tileSizeVoxels       = (int)MathF.Ceiling(tileWorldSize / options.CellSize) + (2 * borderSizeVoxels);

        return new
        (
            tilesPerAxis,
            tileWorldSize,
            1.0f / tileWorldSize,
            walkableClimbVoxels,
            walkableHeightVoxels,
            walkableRadiusVoxels,
            normalCos * normalCos,
            borderSizeVoxels,
            borderSizeWorld,
            tileSizeVoxels,
            tileSizeVoxels
        );
    }

    private static List<GroundRasterizer.TileJob>?[] BucketScene
    (
        BuildScene   scene,
        TileGridSpec spec
    )
    {
        var tileCount = spec.TilesPerAxis * spec.TilesPerAxis;
        var buckets   = new List<GroundRasterizer.TileJob>?[tileCount];

        foreach (var mesh in scene.Meshes.Values)
        {
            foreach (var instance in mesh.Instances)
            {
                foreach (var part in mesh.Parts)
                {
                    if (part.Vertices.Count   == 0 ||
                        part.Primitives.Count == 0)
                    {
                        continue;
                    }

                    var worldBounds = GroundRasterizer.TransformBounds(instance.WorldTransform, part.LocalBounds);

                    if (worldBounds.Max.X < WorldBounds.MIN ||
                        worldBounds.Min.X > WorldBounds.MAX ||
                        worldBounds.Max.Z < WorldBounds.MIN ||
                        worldBounds.Min.Z > WorldBounds.MAX)
                    {
                        continue;
                    }

                    var minX = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Min.X - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var maxX = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Max.X + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var minZ = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Min.Z - spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );
                    var maxZ = Math.Clamp
                    (
                        (int)MathF.Floor((worldBounds.Max.Z + spec.BorderSizeWorld - WorldBounds.MIN) * spec.InvTileWorldSize),
                        0,
                        spec.TilesPerAxis - 1
                    );

                    var job = new GroundRasterizer.TileJob(part, instance, worldBounds);

                    for (var z = minZ; z <= maxZ; ++z)
                    {
                        var rowBase = z * spec.TilesPerAxis;

                        for (var x = minX; x <= maxX; ++x)
                        {
                            var idx = rowBase + x;
                            buckets[idx] ??= [];
                            buckets[idx]!.Add(job);
                        }
                    }
                }
            }
        }

        return buckets;
    }

    private static List<int> CollectNonEmptyTiles
    (
        List<GroundRasterizer.TileJob>?[] buckets
    )
    {
        var nonEmpty = new List<int>();

        for (var i = 0; i < buckets.Length; ++i)
        {
            if (buckets[i] is { Count: > 0 })
            {
                nonEmpty.Add(i);
            }
        }

        nonEmpty.Sort((lhs, rhs) => buckets[rhs]!.Count.CompareTo(buckets[lhs]!.Count));
        return nonEmpty;
    }

    private static TileBuildResult BuildTile
    (
        int                            tileX,
        int                            tileZ,
        List<GroundRasterizer.TileJob> jobs,
        GroundBuildOptions             options,
        TileGridSpec                   spec,
        ThreadScratch                  scratch
    )
    {
        var telemetry = scratch.Telemetry;
        var tileMin = new Vector3
        (
            WorldBounds.MIN + (tileX * spec.TileWorldSize) - spec.BorderSizeWorld,
            WorldBounds.MIN,
            WorldBounds.MIN + (tileZ * spec.TileWorldSize) - spec.BorderSizeWorld
        );
        var tileMax = new Vector3
        (
            WorldBounds.MIN + ((tileX + 1) * spec.TileWorldSize) + spec.BorderSizeWorld,
            WorldBounds.MAX,
            WorldBounds.MIN + ((tileZ + 1) * spec.TileWorldSize) + spec.BorderSizeWorld
        );

        var shf = new RcHeightfield
        (
            spec.TileSizeXVoxels,
            spec.TileSizeZVoxels,
            tileMin.ToRecast(),
            tileMax.ToRecast(),
            options.CellSize,
            options.CellHeight,
            spec.BorderSizeVoxels,
            scratch.SpanPool
        );

        GroundRasterizer.RasterizeJobs
        (
            CollectionsMarshal.AsSpan(jobs),
            shf,
            spec.WalkableNormalThresholdSq,
            spec.WalkableClimbVoxels,
            telemetry
        );

        if (options.Filtering.HasFlag(NavmeshFilter.LowHangingObstacles))
        {
            RcFilters.FilterLowHangingWalkableObstacles(telemetry, spec.WalkableClimbVoxels, shf);
        }

        if (options.Filtering.HasFlag(NavmeshFilter.LedgeSpans))
        {
            RcFilters.FilterLedgeSpans(telemetry, spec.WalkableHeightVoxels, spec.WalkableClimbVoxels, shf);
        }

        if (options.Filtering.HasFlag(NavmeshFilter.WalkableLowHeightSpans))
        {
            RcFilters.FilterWalkableLowHeightSpans(telemetry, spec.WalkableHeightVoxels, shf);
        }

        var chf = RcCompacts.BuildCompactHeightfield(telemetry, spec.WalkableHeightVoxels, spec.WalkableClimbVoxels, shf);

        if (chf.spanCount == 0)
        {
            return new(null, 0, 0, 0);
        }

        RcAreas.ErodeWalkableArea(telemetry, spec.WalkableRadiusVoxels, chf);
        RcAreas.MedianFilterWalkableArea(telemetry, chf);

        var regionMinArea   = (int)(options.RegionMinSize   * options.RegionMinSize);
        var regionMergeArea = (int)(options.RegionMergeSize * options.RegionMergeSize);

        switch (options.Partitioning)
        {
            case RcPartition.WATERSHED:
                RcRegions.BuildDistanceField(telemetry, chf);
                RcRegions.BuildRegions(telemetry, chf, regionMinArea, regionMergeArea);
                break;
            case RcPartition.MONOTONE:
                RcRegions.BuildRegionsMonotone(telemetry, chf, regionMinArea, regionMergeArea);
                break;
            default:
                RcRegions.BuildLayerRegions(telemetry, chf, regionMinArea);
                break;
        }

        var effectivePolyMaxEdgeLen = options.PolyMaxEdgeLen > 0f ?
                                          options.PolyMaxEdgeLen :
                                          options.AgentRadius * 8f;
        var polyMaxEdgeLenVoxels = (int)(effectivePolyMaxEdgeLen / options.CellSize);
        var cset = RcContours.BuildContours
        (
            telemetry,
            chf,
            options.PolyMaxSimplificationError,
            polyMaxEdgeLenVoxels,
            RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES
        );

        var pmesh = RcMeshs.BuildPolyMesh(telemetry, cset, options.PolyMaxVerts);

        if (pmesh.npolys == 0)
        {
            return new(null, 0, 0, 0);
        }

        for (var i = 0; i < pmesh.npolys; ++i)
        {
            var area = pmesh.areas[i] == 0 ?
                           NavmeshArea.Null :
                           NavmeshArea.Ground;
            pmesh.areas[i] = (int)area;
            pmesh.flags[i] = area == NavmeshArea.Null ?
                                 (int)NavmeshPolyFlags.None :
                                 (int)NavmeshPolyFlags.Ground;
        }

        var detailSampleDist = options.FastBuild || options.DetailSampleDist < 0.9f ?
                                   0f :
                                   options.CellSize * options.DetailSampleDist;
        var               detailSampleMaxError = options.CellHeight * options.DetailMaxSampleError;
        RcPolyMeshDetail? dmesh                = null;

        if (detailSampleDist > 0f)
        {
            dmesh = RcMeshDetails.BuildPolyMeshDetail(telemetry, pmesh, chf, detailSampleDist, detailSampleMaxError);
        }

        var createParams = new DtNavMeshCreateParams
        {
            verts            = pmesh.verts,
            vertCount        = pmesh.nverts,
            polys            = pmesh.polys,
            polyFlags        = pmesh.flags,
            polyAreas        = pmesh.areas,
            polyCount        = pmesh.npolys,
            nvp              = pmesh.nvp,
            detailMeshes     = dmesh?.meshes,
            detailVerts      = dmesh?.verts,
            detailVertsCount = dmesh?.nverts ?? 0,
            detailTris       = dmesh?.tris,
            detailTriCount   = dmesh?.ntris ?? 0,
            tileX            = tileX,
            tileZ            = tileZ,
            tileLayer        = 0,
            bmin             = pmesh.bmin,
            bmax             = pmesh.bmax,
            walkableHeight   = options.AgentHeight,
            walkableRadius   = options.AgentRadius,
            walkableClimb    = options.AgentMaxClimb,
            cs               = options.CellSize,
            ch               = options.CellHeight,
            buildBvTree      = true
        };

        var climbDownCount  = 0;
        var edgeJumpCount   = 0;
        var upwardJumpCount = 0;
        var acceptedLinks   = new HashSet<LinkDedupeKey>();

        if (options.GenerateClimbDownLinks ||
            options.GenerateEdgeJumpLinks)
        {
            var builderResult   = new RcBuilderResult(tileX, tileZ, shf, chf, cset, pmesh, dmesh, telemetry);
            var jumpLinkBuilder = new DtJumpLinkBuilder([builderResult]);

            if (options.GenerateClimbDownLinks)
            {
                var cfg = new DtJumpLinkBuilderConfig
                (
                    options.CellSize,
                    options.CellHeight,
                    options.AgentRadius,
                    options.AgentHeight,
                    options.AgentMaxClimb,
                    options.GroundTolerance,
                    -options.AgentRadius * 0.2f,
                    WorldCharacterPhysics.MOVE_SPEED,
                    WorldCharacterPhysics.MOVE_SPEED * WorldCharacterPhysics.SPRINT_SPEED_MULTIPLIER,
                    0f,
                    WorldCharacterPhysics.GRAVITY,
                    -options.ClimbDownMaxHeight,
                    -options.ClimbDownMinHeight
                );
                climbDownCount = AddJumpLinks
                (
                    createParams,
                    jumpLinkBuilder.Build(cfg, DtJumpLinkType.EDGE_CLIMB_DOWN),
                    options,
                    NavmeshArea.GeneratedClimbDown,
                    NavmeshPolyFlags.GeneratedClimbDown,
                    NavmeshOffMeshKind.GeneratedClimbDown,
                    acceptedLinks
                );
            }

            if (options.GenerateEdgeJumpLinks)
            {
                var cfg = new DtJumpLinkBuilderConfig
                (
                    options.CellSize,
                    options.CellHeight,
                    options.AgentRadius,
                    options.AgentHeight,
                    options.AgentMaxClimb,
                    options.GroundTolerance,
                    -options.AgentRadius * 0.2f,
                    WorldCharacterPhysics.MOVE_SPEED,
                    WorldCharacterPhysics.MOVE_SPEED * WorldCharacterPhysics.SPRINT_SPEED_MULTIPLIER,
                    WorldCharacterPhysics.JUMP_SPEED,
                    WorldCharacterPhysics.GRAVITY,
                    -options.EdgeJumpMaxDrop,
                    -options.EdgeJumpMinDrop
                );
                edgeJumpCount = AddJumpLinks
                (
                    createParams,
                    jumpLinkBuilder.Build(cfg, DtJumpLinkType.EDGE_JUMP),
                    options,
                    NavmeshArea.GeneratedEdgeJump,
                    NavmeshPolyFlags.GeneratedEdgeJump,
                    NavmeshOffMeshKind.GeneratedEdgeJump,
                    acceptedLinks
                );
            }
        }

        if (options.GenerateUpwardJumpLinks)
        {
            var upwardLinks = UpwardJumpLinkGenerator.Generate(chf, options);

            foreach (var link in upwardLinks)
            {
                var key = new LinkDedupeKey
                (
                    (int)NavmeshOffMeshKind.GeneratedUpwardJump,
                    Quantize(link.Start.X),
                    Quantize(link.Start.Y),
                    Quantize(link.Start.Z),
                    Quantize(link.End.X),
                    Quantize(link.End.Y),
                    Quantize(link.End.Z)
                );

                if (!acceptedLinks.Add(key))
                {
                    continue;
                }

                createParams.AddOffMeshConnection
                (
                    link.Start,
                    link.End,
                    options.AgentRadius,
                    false,
                    0,
                    NavmeshArea.GeneratedUpwardJump,
                    NavmeshPolyFlags.GeneratedUpwardJump,
                    NavmeshOffMeshKind.GeneratedUpwardJump
                );
                upwardJumpCount++;
            }
        }

        var meshData = DtNavMeshBuilder.CreateNavMeshData(createParams);
        return new(meshData, climbDownCount, edgeJumpCount, upwardJumpCount);
    }

    private static int AddJumpLinks
    (
        DtNavMeshCreateParams  createParams,
        List<DtJumpLink>       links,
        GroundBuildOptions     options,
        NavmeshArea            area,
        NavmeshPolyFlags       flags,
        NavmeshOffMeshKind     kind,
        HashSet<LinkDedupeKey> acceptedLinks
    )
    {
        var acceptedCount = 0;

        foreach (var link in links)
        {
            RcVec3f prev = default;

            for (var i = 0; i < link.startSamples.Length; ++i)
            {
                var p = link.startSamples[i].p;
                var q = link.endSamples[i].p;

                if (i                     != 0 &&
                    RcVec.Dist2D(prev, p) <= options.AgentRadius)
                {
                    continue;
                }

                var start                = p.ToSystem();
                var end                  = q.ToSystem();
                var delta                = end                 - start;
                var horizontalDistanceSq = (delta.X * delta.X) + (delta.Z * delta.Z);
                var verticalDistanceAbs  = MathF.Abs(delta.Y);

                if (horizontalDistanceSq <= options.AgentRadius   * options.AgentRadius * 4f &&
                    verticalDistanceAbs  <= options.AgentMaxClimb * 1.25f)
                {
                    continue;
                }

                if (verticalDistanceAbs > options.EdgeJumpMaxDrop + options.AgentHeight)
                {
                    continue;
                }

                var key = new LinkDedupeKey
                (
                    (int)kind,
                    Quantize(start.X),
                    Quantize(start.Y),
                    Quantize(start.Z),
                    Quantize(end.X),
                    Quantize(end.Y),
                    Quantize(end.Z)
                );

                if (!acceptedLinks.Add(key))
                {
                    continue;
                }

                createParams.AddOffMeshConnection(start, end, options.AgentRadius, false, 0, area, flags, kind);
                prev = p;
                acceptedCount++;
            }
        }

        return acceptedCount;
    }

    private static int Quantize
    (
        float value
    ) =>
        (int)MathF.Round(value * 4f);
}
