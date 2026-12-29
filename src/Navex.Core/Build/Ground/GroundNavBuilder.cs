using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Extras.Jumplink;
using DotRecast.Recast;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Data.Ground;
using Navex.Core.Extensions;
using Navex.Core.Storage;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

public sealed class GroundNavBuilder : IGroundBuilder
{
    private sealed class ThreadScratch
    (
        int cellCount
    )
    {
        public RcContext Telemetry { get; } = new()
        {
            TimersEnabled = false
        };

        public RcSpanPool SpanPool { get; } = new();

        public uint[] SpanBuffer { get; } = new uint[cellCount];

        public Vector3[] VertexBuffer { get; private set; } = [];

        public Vector3[] EnsureVertexBuffer
        (
            int count
        )
        {
            if (VertexBuffer.Length < count)
                VertexBuffer = new Vector3[Math.Max(count, VertexBuffer.Length * 2)];

            return VertexBuffer;
        }

        public void Reset() =>
            SpanPool.Reset();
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

    public int MaxDegreeOfParallelism { get; init; }

    public SemaphoreSlim? ConcurrencySlots { get; init; }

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

        var plan      = GroundTileBucketer.CreatePlan(scene, options);
        var tiles     = BuildTiles(plan, null, options, progress, cancel);
        var diveLayer = DiveLayerBuilder.Build(scene, cancel);
        var metadata = new NavDataMetadata
        (
            cacheKey,
            GroundTilePackStore.MANIFEST_FORMAT_VERSION,
            options.SceneVersion,
            options.CustomizationVersion,
            options.ComputeBuildSignature()
        );

        return Assemble(metadata, plan.Spec, tiles, diveLayer);
    }

    public IReadOnlyList<GroundBuiltTile> BuildTiles
    (
        GroundTilePlan          plan,
        IReadOnlySet<int>?      tileIndexFilter,
        GroundBuildOptions      options,
        IBuildProgressReporter? progress = null,
        CancellationToken       cancel   = default
    ) =>
        BuildTiles(plan, tileIndexFilter, options, progress, null, cancel);

    public IReadOnlyList<GroundBuiltTile> BuildTiles
    (
        GroundTilePlan                  plan,
        IReadOnlySet<int>?              tileIndexFilter,
        GroundBuildOptions              options,
        IBuildProgressReporter?         progress,
        Action<GroundBuildDiagnostics>? reportDiagnostics,
        CancellationToken               cancel = default
    )
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);

        var targetBuckets = new List<GroundTileBucket>(plan.Tiles.Count);
        var buildStart    = Stopwatch.GetTimestamp();

        foreach (var bucket in plan.Tiles)
        {
            if (tileIndexFilter != null &&
                !tileIndexFilter.Contains(bucket.TileIndex))
                continue;

            targetBuckets.Add(bucket);
        }

        targetBuckets.Sort((lhs, rhs) => rhs.Jobs.Count.CompareTo(lhs.Jobs.Count));

        var totalTiles     = targetBuckets.Count;
        var builtResults   = new GroundBuiltTile[totalTiles];
        var completedTiles = 0;
        var diagnostics    = new GroundBuildDiagnosticsAccumulator(plan.Scene, totalTiles, buildStart);
        reportDiagnostics?.Invoke(diagnostics.Snapshot);

        progress?.Report(0d);

        if (totalTiles > 0)
        {
            var nextTile = -1;
            var maxParallelism = MaxDegreeOfParallelism > 0 ?
                                     MaxDegreeOfParallelism :
                                     Math.Max(1, Environment.ProcessorCount);
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxParallelism,
                CancellationToken      = cancel
            };

            Parallel.For
            (
                0,
                Math.Min(totalTiles, maxParallelism),
                parallelOptions,
                (_, state) =>
                {
                    if (Volatile.Read(ref nextTile) >= totalTiles - 1)
                        return;

                    var scratch = new ThreadScratch(plan.Spec.TileSizeXVoxels * plan.Spec.TileSizeZVoxels);

                    while (!state.ShouldExitCurrentIteration)
                    {
                        var index = Interlocked.Increment(ref nextTile);

                        if (index >= totalTiles)
                            break;

                        cancel.ThrowIfCancellationRequested();
                        ConcurrencySlots?.Wait(cancel);

                        try
                        {
                            var bucket = targetBuckets[index];
                            scratch.Reset();

                            var (builtTile, tileDiagnostics) = BuildTile(bucket, options, plan.Spec, scratch);
                            builtResults[index]              = builtTile;
                            diagnostics.Add(tileDiagnostics);

                            if (diagnostics.CompletedTileCount % DIAGNOSTICS_REPORT_TILE_INTERVAL == 0 ||
                                diagnostics.CompletedTileCount                                    == totalTiles)
                                reportDiagnostics?.Invoke(diagnostics.Snapshot);
                        }
                        finally
                        {
                            ConcurrencySlots?.Release();
                        }

                        var done = Interlocked.Increment(ref completedTiles);
                        progress?.Report(done / (double)totalTiles);
                    }
                }
            );
        }
        else
            progress?.Report(1d);

        return builtResults;
    }

    public static GroundNavData Assemble
    (
        NavDataMetadata                metadata,
        GroundTileGridSpec             spec,
        IReadOnlyList<GroundBuiltTile> tiles,
        DiveLayerData                  diveLayer
    )
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentNullException.ThrowIfNull(diveLayer);

        var navMesh = new DtNavMesh();
        navMesh.Init(spec.CreateNavMeshParams(), GroundTileGridSpec.POLY_MAX_VERTS);

        var totalDropDown   = 0;
        var totalUpwardJump = 0;

        foreach (var built in tiles)
        {
            totalDropDown   += built.DropDownLinks;
            totalUpwardJump += built.UpwardJumpLinks;

            if (built.MeshData != null)
                navMesh.AddTile(built.MeshData, 0, 0, out _);
        }

        return new(metadata, navMesh, totalDropDown, totalUpwardJump, diveLayer);
    }

    private static (GroundBuiltTile Tile, GroundTileBuildDiagnostics Diagnostics) BuildTile
    (
        GroundTileBucket   bucket,
        GroundBuildOptions options,
        GroundTileGridSpec spec,
        ThreadScratch      scratch
    )
    {
        var tileX                = bucket.TileX;
        var tileZ                = bucket.TileZ;
        var telemetry            = scratch.Telemetry;
        var sphereErosionMs      = 0d;
        var regionMs             = 0d;
        var contourAndPolyMeshMs = 0d;
        var detailMeshMs         = 0d;
        var jumpLinkMs           = 0d;
        var navMeshDataMs        = 0d;
        var jumpLinkDiagnostics  = GroundJumpLinkDiagnostics.Empty;
        var nonNullSpanCount     = 0;
        var polygonCount         = 0;
        var dropDownCount        = 0;
        var upwardJumpCount      = 0;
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
            GroundTileGridSpec.CELL_SIZE,
            GroundTileGridSpec.CELL_HEIGHT,
            spec.BorderSizeVoxels,
            scratch.SpanPool,
            scratch.SpanBuffer
        );

        var stageStart = Stopwatch.GetTimestamp();
        var rasterDiagnostics = GroundRasterizer.RasterizeJobs
        (
            CollectionsMarshal.AsSpan(bucket.Jobs),
            shf,
            spec.WalkableNormalThresholdSq,
            1,
            scratch.EnsureVertexBuffer
        );
        var rasterMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

        stageStart = Stopwatch.GetTimestamp();
        RcFilters.FilterWalkableLowHeightSpans(telemetry, spec.WalkableHeightVoxels, shf);
        RcFilters.BridgeWalkableLowObstacles
        (
            telemetry,
            spec.WalkableHeightVoxels,
            spec.WalkableClimbVoxels,
            spec.LowObstacleBridgeWidthVoxels,
            BRIDGEABLE_GROUND_AREA_MASK,
            (int)NavmeshArea.Ground,
            shf
        );
        var lowHeightFilterMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

        stageStart = Stopwatch.GetTimestamp();
        var chf                  = RcCompacts.BuildCompactHeightfield(telemetry, spec.WalkableHeightVoxels, spec.WalkableClimbVoxels, shf);
        var compactHeightfieldMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        var compactSpanCount     = chf.spanCount;

        if (chf.spanCount == 0)
            return (new(tileX, tileZ, bucket.Hash, null, 0, 0), CreateDiagnostics());

        stageStart = Stopwatch.GetTimestamp();
        RcAreas.ErodeWalkableAreaBySphere
        (
            telemetry,
            shf,
            chf,
            WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y,
            WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
            spec.WalkableSlopeTan
        );
        RcAreas.ErodeWalkableBoundaryPreservingNarrow(telemetry, chf);
        MarkNarrowAndSteepStepSpans(chf);
        sphereErosionMs  = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        nonNullSpanCount = chf.areas.Count(area => area != 0);

        stageStart = Stopwatch.GetTimestamp();
        RcRegions.BuildRegionsMonotone(telemetry, chf, REGION_MIN_AREA, REGION_MERGE_AREA);
        regionMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

        const int POLY_MAX_EDGE_LEN_VOXELS = (int)(POLY_MAX_EDGE_LEN / GroundTileGridSpec.CELL_SIZE);
        stageStart = Stopwatch.GetTimestamp();
        var cset = RcContours.BuildContours
        (
            telemetry,
            chf,
            POLY_MAX_SIMPLIFICATION_ERROR,
            POLY_MAX_EDGE_LEN_VOXELS,
            RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES
        );

        var pmesh = RcMeshs.BuildPolyMesh(telemetry, cset, GroundTileGridSpec.POLY_MAX_VERTS);
        contourAndPolyMeshMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        polygonCount         = pmesh.npolys;

        if (pmesh.npolys == 0)
            return (new(tileX, tileZ, bucket.Hash, null, 0, 0), CreateDiagnostics());

        AssignPolyAreasAndFlags(pmesh);

        stageStart = Stopwatch.GetTimestamp();
        var dmesh = RcMeshDetails.BuildPolyMeshDetail
        (
            telemetry,
            pmesh,
            chf,
            GroundTileGridSpec.CELL_SIZE   * DETAIL_SAMPLE_DIST,
            GroundTileGridSpec.CELL_HEIGHT * DETAIL_MAX_SAMPLE_ERROR
        );
        detailMeshMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

        var createParams = CreateNavMeshCreateParams(tileX, tileZ, pmesh, dmesh);
        stageStart = Stopwatch.GetTimestamp();
        (dropDownCount, upwardJumpCount, jumpLinkDiagnostics) = PopulateJumpLinks
        (
            options,
            tileX,
            tileZ,
            shf,
            chf,
            cset,
            pmesh,
            dmesh,
            telemetry,
            createParams
        );
        jumpLinkMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

        stageStart = Stopwatch.GetTimestamp();
        var meshData = DtNavMeshBuilder.CreateNavMeshData(createParams);
        navMeshDataMs = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        return (new(tileX, tileZ, bucket.Hash, meshData, dropDownCount, upwardJumpCount), CreateDiagnostics());

        GroundTileBuildDiagnostics CreateDiagnostics() =>
            new
            (
                tileX,
                tileZ,
                bucket.Jobs.Count,
                rasterDiagnostics.TransformedVertexCount,
                rasterDiagnostics.InspectedTriangleCount,
                rasterDiagnostics.RejectedPrimitiveCount,
                rasterDiagnostics.OutsideTileTriangleCount,
                rasterDiagnostics.DegenerateTriangleCount,
                rasterDiagnostics.SubmittedTriangleCount,
                compactSpanCount,
                nonNullSpanCount,
                polygonCount,
                dropDownCount,
                upwardJumpCount,
                rasterMs,
                lowHeightFilterMs,
                compactHeightfieldMs,
                sphereErosionMs,
                regionMs,
                contourAndPolyMeshMs,
                detailMeshMs,
                jumpLinkMs,
                navMeshDataMs
            )
            {
                JumpLinks = jumpLinkDiagnostics
            };
    }

    private static void MarkNarrowAndSteepStepSpans
    (
        RcCompactHeightfield chf
    )
    {
        if (chf.spanCount == 0)
            return;

        var width      = chf.width;
        var height     = chf.height;
        var isBoundary = ArrayPool<bool>.Shared.Rent(chf.spanCount);

        try
        {
            for (var z = 0; z < height; ++z)
            for (var x = 0; x < width; ++x)
            {
                ref readonly var cell = ref chf.cells[x + (z * width)];

                for (int spanIdx = cell.index, endIdx = cell.index + cell.count; spanIdx < endIdx; ++spanIdx)
                {
                    if (chf.areas[spanIdx] == RcRecast.RC_NULL_AREA)
                    {
                        isBoundary[spanIdx] = true;
                        continue;
                    }

                    ref readonly var span     = ref chf.spans[spanIdx];
                    var              boundary = false;

                    for (var dir = 0; dir < 4; ++dir)
                    {
                        var con = RcRecast.GetCon(span, dir);

                        if (con == RcRecast.RC_NOT_CONNECTED)
                        {
                            boundary = true;
                            break;
                        }

                        var nx   = x                                  + RcRecast.GetDirOffsetX(dir);
                        var nz   = z                                  + RcRecast.GetDirOffsetY(dir);
                        var nIdx = chf.cells[nx + (nz * width)].index + con;

                        if (chf.areas[nIdx] == RcRecast.RC_NULL_AREA)
                        {
                            boundary = true;
                            break;
                        }
                    }

                    isBoundary[spanIdx] = boundary;
                }
            }

            for (var z = 0; z < height; ++z)
            for (var x = 0; x < width; ++x)
            {
                ref readonly var cell = ref chf.cells[x + (z * width)];

                for (int spanIdx = cell.index, endIdx = cell.index + cell.count; spanIdx < endIdx; ++spanIdx)
                {
                    if (chf.areas[spanIdx] != (int)NavmeshArea.Ground)
                        continue;

                    ref readonly var span            = ref chf.spans[spanIdx];
                    var              hasInteriorNbr  = false;
                    var              hasSteepStepNbr = false;

                    for (var dir = 0; dir < 4; ++dir)
                    {
                        var con = RcRecast.GetCon(span, dir);

                        if (con == RcRecast.RC_NOT_CONNECTED)
                            continue;

                        var nx   = x                                  + RcRecast.GetDirOffsetX(dir);
                        var nz   = z                                  + RcRecast.GetDirOffsetY(dir);
                        var nIdx = chf.cells[nx + (nz * width)].index + con;

                        if (chf.areas[nIdx] == RcRecast.RC_NULL_AREA)
                            continue;

                        if (!isBoundary[nIdx])
                            hasInteriorNbr = true;

                        if (Math.Abs(chf.spans[nIdx].y - span.y) > STEEP_STEP_PENALTY_VOXELS)
                            hasSteepStepNbr = true;
                    }

                    if (hasSteepStepNbr ||
                        (isBoundary[spanIdx] && !hasInteriorNbr))
                        chf.areas[spanIdx] = (int)NavmeshArea.NarrowGround;
                }
            }
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(isBoundary);
        }
    }

    private static void AssignPolyAreasAndFlags
    (
        RcPolyMesh pmesh
    )
    {
        for (var i = 0; i < pmesh.npolys; ++i)
        {
            var (area, flags) = pmesh.areas[i] switch
            {
                0                                 => (NavmeshArea.Null, NavmeshPolyFlags.None),
                (int)NavmeshArea.Water            => (NavmeshArea.Water, NavmeshPolyFlags.Water),
                (int)NavmeshArea.UnlandableGround => (NavmeshArea.UnlandableGround, NavmeshPolyFlags.Ground | NavmeshPolyFlags.Unlandable),
                (int)NavmeshArea.NarrowGround     => (NavmeshArea.NarrowGround, NavmeshPolyFlags.Ground),
                _                                 => (NavmeshArea.Ground, NavmeshPolyFlags.Ground)
            };
            pmesh.areas[i] = (int)area;
            pmesh.flags[i] = (int)flags;
        }
    }

    private static DtNavMeshCreateParams CreateNavMeshCreateParams
    (
        int              tileX,
        int              tileZ,
        RcPolyMesh       pmesh,
        RcPolyMeshDetail dmesh
    ) =>
        new()
        {
            verts            = pmesh.verts,
            vertCount        = pmesh.nverts,
            polys            = pmesh.polys,
            polyFlags        = pmesh.flags,
            polyAreas        = pmesh.areas,
            polyCount        = pmesh.npolys,
            nvp              = pmesh.nvp,
            detailMeshes     = dmesh.meshes,
            detailVerts      = dmesh.verts,
            detailVertsCount = dmesh.nverts,
            detailTris       = dmesh.tris,
            detailTriCount   = dmesh.ntris,
            tileX            = tileX,
            tileZ            = tileZ,
            tileLayer        = 0,
            bmin             = pmesh.bmin,
            bmax             = pmesh.bmax,
            walkableHeight   = WorldCharacterPhysics.CHARACTER_HEIGHT,
            walkableRadius   = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
            walkableClimb    = WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
            cs               = GroundTileGridSpec.CELL_SIZE,
            ch               = GroundTileGridSpec.CELL_HEIGHT,
            buildBvTree      = true
        };

    private static (int DropDownCount, int UpwardJumpCount, GroundJumpLinkDiagnostics Diagnostics) PopulateJumpLinks
    (
        GroundBuildOptions    options,
        int                   tileX,
        int                   tileZ,
        RcHeightfield         shf,
        RcCompactHeightfield  chf,
        RcContourSet          cset,
        RcPolyMesh            pmesh,
        RcPolyMeshDetail      dmesh,
        RcContext             telemetry,
        DtNavMeshCreateParams createParams
    )
    {
        if (options is { GenerateDropDownLinks: false, GenerateUpwardJumpLinks: false })
            return (0, 0, GroundJumpLinkDiagnostics.Empty);

        var dropDownCount         = 0;
        var upwardJumpCount       = 0;
        var dropDownDiagnostics   = new GroundJumpLinkTypeDiagnostics();
        var upwardJumpDiagnostics = new GroundJumpLinkTypeDiagnostics();
        var acceptedLinks         = new HashSet<LinkDedupeKey>();
        var builderResult         = new RcBuilderResult(tileX, tileZ, shf, chf, cset, pmesh, dmesh, telemetry);
        var jumpLinkBuilder       = new DtJumpLinkBuilder([builderResult]);

        if (options.GenerateDropDownLinks)
        {
            var dropConfig = new DtJumpLinkBuilderConfig
            (
                GroundTileGridSpec.CELL_SIZE,
                GroundTileGridSpec.CELL_HEIGHT,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
                WorldCharacterPhysics.CHARACTER_HEIGHT,
                WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                -WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.2f,
                0f,
                WorldCharacterPhysics.MOVE_SPEED,
                0f,
                WorldCharacterPhysics.GRAVITY,
                -DROP_DOWN_MAX_HEIGHT,
                -DROP_DOWN_MIN_HEIGHT,
                WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y,
                DROP_DOWN_MIN_EDGE_LENGTH,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS + 0.10f,
                walkableDetourRatio: DROP_DOWN_WALKABLE_DETOUR_RATIO,
                walkableDetourMargin: DROP_DOWN_WALKABLE_DETOUR_MARGIN,
                sampleSpacing: DROP_DOWN_SAMPLE_SPACING,
                adjacentMergeDistance: DROP_DOWN_ADJACENT_MERGE_DIST,
                edgeSampleStep: WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
                radialScanStep: WorldCharacterPhysics.COLLISION_SPHERE_RADIUS
            );
            var dropDownLinks = jumpLinkBuilder.Build(dropConfig, DtJumpLinkType.EDGE_CLIMB_DOWN);
            var addStart      = Stopwatch.GetTimestamp();
            dropDownCount = AddJumpLinks
            (
                createParams,
                dropDownLinks,
                NavmeshArea.GeneratedDropDown,
                NavmeshPolyFlags.GeneratedDropDown,
                NavmeshOffMeshKind.GeneratedDropDown,
                DROP_DOWN_MAX_HEIGHT + WorldCharacterPhysics.CHARACTER_HEIGHT,
                acceptedLinks
            );
            dropDownDiagnostics = GroundJumpLinkTypeDiagnostics.From
            (
                jumpLinkBuilder.LatestDiagnostics,
                Stopwatch.GetElapsedTime(addStart).TotalMilliseconds
            );
        }

        if (options.GenerateUpwardJumpLinks)
        {
            var upwardConfig = new DtJumpLinkBuilderConfig
            (
                GroundTileGridSpec.CELL_SIZE,
                GroundTileGridSpec.CELL_HEIGHT,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
                WorldCharacterPhysics.CHARACTER_HEIGHT,
                WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                -GroundTileGridSpec.CELL_SIZE    * 0.5f,
                WorldCharacterPhysics.MOVE_SPEED * UPWARD_JUMP_MIN_SPEED_RATIO,
                WorldCharacterPhysics.MOVE_SPEED,
                WorldCharacterPhysics.JUMP_SPEED,
                WorldCharacterPhysics.GRAVITY,
                UPWARD_JUMP_MIN_HEIGHT,
                UPWARD_JUMP_MAX_HEIGHT,
                WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y,
                UPWARD_JUMP_MIN_EDGE_LENGTH,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS + 0.10f,
                UPWARD_JUMP_MAX_SCAN_DIST,
                UPWARD_JUMP_WALKABLE_DETOUR_RATIO,
                UPWARD_JUMP_WALKABLE_DETOUR_MARGIN,
                UPWARD_JUMP_SAMPLE_SPACING,
                UPWARD_JUMP_ADJACENT_MERGE_DIST,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
                WorldCharacterPhysics.COLLISION_SPHERE_RADIUS
            );
            var upwardLinks = jumpLinkBuilder.Build(upwardConfig, DtJumpLinkType.EDGE_CLIMB_UP);
            var addStart    = Stopwatch.GetTimestamp();
            upwardJumpCount = AddJumpLinks
            (
                createParams,
                upwardLinks,
                NavmeshArea.GeneratedUpwardJump,
                NavmeshPolyFlags.GeneratedUpwardJump,
                NavmeshOffMeshKind.GeneratedUpwardJump,
                UPWARD_JUMP_MAX_HEIGHT + 0.10f,
                acceptedLinks
            );
            upwardJumpDiagnostics = GroundJumpLinkTypeDiagnostics.From
            (
                jumpLinkBuilder.LatestDiagnostics,
                Stopwatch.GetElapsedTime(addStart).TotalMilliseconds
            );
        }

        return
            (
                dropDownCount,
                upwardJumpCount,
                new GroundJumpLinkDiagnostics(dropDownDiagnostics, upwardJumpDiagnostics)
            );
    }

    private static int AddJumpLinks
    (
        DtNavMeshCreateParams  createParams,
        List<DtJumpLink>       links,
        NavmeshArea            area,
        NavmeshPolyFlags       flags,
        NavmeshOffMeshKind     kind,
        float                  maxVerticalDistance,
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
                    RcVec.Dist2D(prev, p) <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS)
                    continue;

                var start                = p.ToSystem();
                var end                  = q.ToSystem();
                var delta                = end                 - start;
                var horizontalDistanceSq = (delta.X * delta.X) + (delta.Z * delta.Z);
                var verticalDistanceAbs  = MathF.Abs(delta.Y);

                if (horizontalDistanceSq <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS &&
                    verticalDistanceAbs  <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT        * 1.25f)
                    continue;

                if (verticalDistanceAbs > maxVerticalDistance)
                    continue;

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
                    continue;

                createParams.AddOffMeshConnection(start, end, WorldCharacterPhysics.COLLISION_SPHERE_RADIUS, false, 0, area, flags, kind);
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

    #region 常量

    private const int REGION_MIN_AREA = 16;

    private const int REGION_MERGE_AREA = 400;

    private const int DIAGNOSTICS_REPORT_TILE_INTERVAL = 8;

    private const float POLY_MAX_EDGE_LEN = 12f;

    private const float POLY_MAX_SIMPLIFICATION_ERROR = 0.75f;

    private const float DETAIL_SAMPLE_DIST = 6f;

    private const float DETAIL_MAX_SAMPLE_ERROR = 2.5f;

    private const float DROP_DOWN_MIN_HEIGHT = 0.45f;

    private const float DROP_DOWN_MAX_HEIGHT = 8f;

    private const float DROP_DOWN_MIN_EDGE_LENGTH = 0.60f;

    private const float DROP_DOWN_WALKABLE_DETOUR_RATIO = 1.5f;

    private const float DROP_DOWN_WALKABLE_DETOUR_MARGIN = 1.0f;

    private const float DROP_DOWN_SAMPLE_SPACING = 4.5f;

    private const float DROP_DOWN_ADJACENT_MERGE_DIST = 4.0f;

    private const float UPWARD_JUMP_MIN_HEIGHT = 0.45f;

    private const float UPWARD_JUMP_MAX_HEIGHT = 1.72f;

    private const float UPWARD_JUMP_MIN_EDGE_LENGTH = 0.30f;

    private const float UPWARD_JUMP_MAX_SCAN_DIST = 2.80f;

    private const float UPWARD_JUMP_WALKABLE_DETOUR_RATIO = 1.6f;

    private const float UPWARD_JUMP_WALKABLE_DETOUR_MARGIN = 1.0f;

    private const float UPWARD_JUMP_MIN_SPEED_RATIO = 0.5f;

    private const float UPWARD_JUMP_SAMPLE_SPACING = 3.5f;

    private const float UPWARD_JUMP_ADJACENT_MERGE_DIST = 3.0f;

    private const ulong BRIDGEABLE_GROUND_AREA_MASK = (1UL << (int)NavmeshArea.Ground) | (1UL << (int)NavmeshArea.UnlandableGround);

    private const int STEEP_STEP_PENALTY_VOXELS = (int)(0.36f / GroundTileGridSpec.CELL_HEIGHT);

    #endregion
}
