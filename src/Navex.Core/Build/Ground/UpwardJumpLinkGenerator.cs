using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Extras.Jumplink;
using DotRecast.Recast;
using Navex.Core.Extensions;
using Navex.Core.World;

namespace Navex.Core.Build.Ground;

internal static class UpwardJumpLinkGenerator
{
    public readonly record struct UpwardJumpLink
    (
        Vector3 Start,
        Vector3 End
    );

    private readonly record struct LinkClusterKey
    (
        int StartX,
        int StartY,
        int StartZ,
        int EndX,
        int EndY,
        int EndZ
    );

    private sealed class GroundHeightCollector
    (
        DtNavMeshQuery query
    ) : IDtPolyQuery
    {
        private RcVec3f probe;
        private float   minY;
        private float   maxY;
        private float   targetY;
        private bool    preferLowest;
        private float   bestMetric;
        private float   bestY;
        private long    bestPolyRef;

        public bool TrySampleLowest
        (
            RcVec3f     point,
            float       minHeight,
            float       maxHeight,
            float       searchRadius,
            out RcVec3f groundPoint,
            out long    polyRef
        ) =>
            TrySample(point, minHeight, maxHeight, minHeight, true, searchRadius, out groundPoint, out polyRef);

        public bool TrySampleClosest
        (
            RcVec3f     point,
            float       minHeight,
            float       maxHeight,
            float       preferredY,
            float       searchRadius,
            out RcVec3f groundPoint,
            out long    polyRef
        ) =>
            TrySample(point, minHeight, maxHeight, preferredY, false, searchRadius, out groundPoint, out polyRef);

        private bool TrySample
        (
            RcVec3f     point,
            float       minHeight,
            float       maxHeight,
            float       preferredY,
            bool        lowest,
            float       searchRadius,
            out RcVec3f groundPoint,
            out long    polyRef
        )
        {
            probe        = point;
            minY         = minHeight;
            maxY         = maxHeight;
            targetY      = preferredY;
            preferLowest = lowest;
            bestMetric   = float.MaxValue;
            bestY        = 0f;
            bestPolyRef  = 0L;

            var midY    = (minHeight + maxHeight) * 0.5f;
            var halfY   = ((maxHeight - minHeight) * 0.5f) + 0.1f;
            var center  = new RcVec3f(point.X,      midY,  point.Z);
            var extents = new RcVec3f(searchRadius, halfY, searchRadius);
            query.QueryPolygons(center, extents, DtQueryNoOpFilter.Shared, this);

            if (bestPolyRef == 0L)
            {
                groundPoint = default;
                polyRef     = 0L;
                return false;
            }

            groundPoint = new RcVec3f(point.X, bestY, point.Z);
            polyRef     = bestPolyRef;
            return true;
        }

        public void Process
        (
            DtMeshTile         tile,
            ReadOnlySpan<int>  polys,
            ReadOnlySpan<long> polyRefs,
            int                count
        )
        {
            var navMesh   = query.GetAttachedNavMesh();
            var tilePolys = tile.data.polys;

            for (var i = 0; i < count; ++i)
            {
                if (!navMesh.GetPolyHeight(tile, tilePolys[polys[i]], probe, out var candidate) ||
                    candidate < minY                                                            ||
                    candidate > maxY)
                    continue;

                var metric = preferLowest ?
                                 candidate :
                                 MathF.Abs(candidate - targetY);

                if (metric < bestMetric)
                {
                    bestMetric  = metric;
                    bestY       = candidate;
                    bestPolyRef = polyRefs[i];
                }
            }
        }
    }

    public static List<UpwardJumpLink> Generate
    (
        RcBuilderResult builderResult,
        DtJumpEdge[]    edges
    )
    {
        var results = new List<UpwardJumpLink>();

        if (edges.Length                   == 0 ||
            builderResult.SolidHeightfiled == null)
            return results;

        var navMeshQuery = DtNavMeshGroundSampler.CreateQuery
        (
            builderResult,
            WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
            WorldCharacterPhysics.CHARACTER_HEIGHT,
            WorldCharacterPhysics.MAX_CLIMB_HEIGHT
        );

        if (navMeshQuery == null)
            return results;

        var solid         = builderResult.SolidHeightfiled;
        var cs            = solid.cs;
        var collector     = new GroundHeightCollector(navMeshQuery);
        var visited       = new HashSet<LinkClusterKey>();
        var polyPathBuf   = new long[WALKABLE_CHECK_MAX_POLYS];
        var straightBuf   = new DtStraightPath[WALKABLE_CHECK_MAX_POLYS];
        var scanStepCount = Math.Max(1, (int)MathF.Ceiling((MAX_SCAN_DIST - MIN_SCAN_DIST) / cs));

        foreach (var edge in edges)
        {
            var edgeVec   = new RcVec3f(edge.sq.X - edge.sp.X, 0f, edge.sq.Z - edge.sp.Z);
            var edgeLenSq = (edgeVec.X * edgeVec.X) + (edgeVec.Z * edgeVec.Z);

            if (edgeLenSq < MIN_EDGE_LENGTH * MIN_EDGE_LENGTH)
                continue;

            var edgeLen   = MathF.Sqrt(edgeLenSq);
            var invLen    = 1f / edgeLen;
            var outNormal = new RcVec3f(edgeVec.Z * invLen, 0f, -edgeVec.X * invLen);
            var sampleCnt = Math.Max(1, (int)MathF.Ceiling(edgeLen / EDGE_SAMPLE_STEP));

            for (var s = 0; s < sampleCnt; ++s)
            {
                var u = (s + 0.5f) / sampleCnt;
                var edgeSample = new RcVec3f
                (
                    edge.sp.X + ((edge.sq.X - edge.sp.X) * u) - (outNormal.X             * START_EDGE_INSET),
                    edge.sp.Y                                 + ((edge.sq.Y - edge.sp.Y) * u),
                    edge.sp.Z + ((edge.sq.Z - edge.sp.Z) * u) - (outNormal.Z             * START_EDGE_INSET)
                );

                if (!collector.TrySampleClosest
                    (
                        edgeSample,
                        edgeSample.Y - WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                        edgeSample.Y + WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                        edgeSample.Y,
                        cs,
                        out var edgeGround,
                        out var edgePolyRef
                    ))
                    continue;

                if (!TryFindLandingPoint
                    (
                        collector,
                        edgeGround,
                        outNormal,
                        MIN_SCAN_DIST,
                        cs,
                        scanStepCount,
                        out var landGround,
                        out var landPolyRef
                    ))
                    continue;

                if (IsAlreadyEasilyWalkable
                    (
                        navMeshQuery,
                        edgePolyRef,
                        edgeGround,
                        landPolyRef,
                        landGround,
                        polyPathBuf,
                        straightBuf
                    ))
                    continue;

                var edgeDeltaY = landGround.Y - edgeGround.Y;

                if (!WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow
                    (
                        edgeDeltaY,
                        WorldCharacterPhysics.MOVE_SPEED,
                        out var minDist,
                        out var maxDist
                    ))
                    continue;

                var edgeToLandDist  = RcVec.Dist2D(edgeGround, landGround);
                var idealTotalDist  = Math.Clamp(minDist        + TAKEOFF_SAFETY_MARGIN, minDist, MathF.Max(minDist, maxDist - 0.15f));
                var desiredBackDist = Math.Clamp(idealTotalDist - edgeToLandDist,        0f,      MAX_TAKEOFF_BACK_DIST);

                FindRunUpTakeoffPoint
                (
                    collector,
                    edgeGround,
                    edgePolyRef,
                    outNormal,
                    desiredBackDist,
                    cs,
                    out var takeoffGround,
                    out var takeoffPolyRef
                );

                var totalDeltaY = landGround.Y - takeoffGround.Y;

                if (totalDeltaY < MIN_JUMP_HEIGHT                            ||
                    totalDeltaY > WorldCharacterPhysics.MAX_SAFE_JUMP_HEIGHT ||
                    !WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow
                    (
                        totalDeltaY,
                        WorldCharacterPhysics.MOVE_SPEED,
                        out var actualMinDist,
                        out var actualMaxDist
                    ))
                    continue;

                var totalDist = RcVec.Dist2D(takeoffGround, landGround);

                if (totalDist < actualMinDist ||
                    totalDist > actualMaxDist)
                    continue;

                if (takeoffPolyRef != edgePolyRef &&
                    IsAlreadyEasilyWalkable
                    (
                        navMeshQuery,
                        takeoffPolyRef,
                        takeoffGround,
                        landPolyRef,
                        landGround,
                        polyPathBuf,
                        straightBuf
                    ))
                    continue;

                if (!HasClearParabolicTrajectory(solid, takeoffGround, landGround, totalDist))
                    continue;

                var start  = takeoffGround.ToSystem();
                var target = landGround.ToSystem();
                var key = new LinkClusterKey
                (
                    Quantize(start.X,  CLUSTER_SCALE),
                    Quantize(start.Y,  CLUSTER_SCALE),
                    Quantize(start.Z,  CLUSTER_SCALE),
                    Quantize(target.X, CLUSTER_SCALE),
                    Quantize(target.Y, CLUSTER_SCALE),
                    Quantize(target.Z, CLUSTER_SCALE)
                );

                if (!visited.Add(key))
                    continue;

                results.Add(new(start, target));
            }
        }

        return results;
    }

    private static bool TryFindLandingPoint
    (
        GroundHeightCollector collector,
        RcVec3f               edgeGround,
        RcVec3f               outNormal,
        float                 minScanDist,
        float                 stepSize,
        int                   stepCount,
        out RcVec3f           landGround,
        out long              landPolyRef
    )
    {
        var minY = edgeGround.Y + MIN_JUMP_HEIGHT;
        var maxY = edgeGround.Y + WorldCharacterPhysics.MAX_SAFE_JUMP_HEIGHT;

        for (var i = 0; i <= stepCount; ++i)
        {
            var dist = minScanDist + (i * stepSize);
            var probe = new RcVec3f
            (
                edgeGround.X + (outNormal.X * dist),
                edgeGround.Y,
                edgeGround.Z + (outNormal.Z * dist)
            );

            if (collector.TrySampleLowest(probe, minY, maxY, stepSize, out landGround, out landPolyRef))
                return true;
        }

        landGround  = default;
        landPolyRef = 0L;
        return false;
    }

    private static void FindRunUpTakeoffPoint
    (
        GroundHeightCollector collector,
        RcVec3f               edgeGround,
        long                  edgePolyRef,
        RcVec3f               outNormal,
        float                 desiredBackDist,
        float                 stepSize,
        out RcVec3f           takeoffGround,
        out long              takeoffPolyRef
    )
    {
        takeoffGround  = edgeGround;
        takeoffPolyRef = edgePolyRef;

        if (desiredBackDist < stepSize * 0.5f)
            return;

        var steps = Math.Clamp((int)MathF.Round(desiredBackDist / stepSize), 1, 10);

        for (var step = 1; step <= steps; ++step)
        {
            var dist = step * stepSize;
            var probe = new RcVec3f
            (
                edgeGround.X - (outNormal.X * dist),
                takeoffGround.Y,
                edgeGround.Z - (outNormal.Z * dist)
            );

            if (!collector.TrySampleClosest
                (
                    probe,
                    takeoffGround.Y - WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                    takeoffGround.Y + WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
                    takeoffGround.Y,
                    stepSize,
                    out var candidate,
                    out var candidatePolyRef
                ))
                return;

            takeoffGround  = candidate;
            takeoffPolyRef = candidatePolyRef;
        }
    }

    private static bool IsAlreadyEasilyWalkable
    (
        DtNavMeshQuery   query,
        long             startRef,
        RcVec3f          startPos,
        long             endRef,
        RcVec3f          endPos,
        long[]           polyPathBuf,
        DtStraightPath[] straightBuf
    )
    {
        if (startRef == endRef)
            return true;

        var pathStatus = query.FindPath
        (
            startRef,
            endRef,
            startPos,
            endPos,
            DtQueryNoOpFilter.Shared,
            polyPathBuf,
            out var polyCount,
            polyPathBuf.Length
        );

        if (pathStatus.Failed()             ||
            polyCount                  <= 0 ||
            polyPathBuf[polyCount - 1] != endRef)
            return false;

        var straightStatus = query.FindStraightPath
        (
            startPos,
            endPos,
            polyPathBuf,
            polyCount,
            straightBuf,
            out var straightCount,
            straightBuf.Length,
            0
        );

        if (straightStatus.Failed() ||
            straightCount <= 1)
            return false;

        var walkDist = 0f;

        for (var i = 1; i < straightCount; ++i)
            walkDist += RcVec3f.Distance(straightBuf[i - 1].pos, straightBuf[i].pos);

        var directDist = RcVec3f.Distance(startPos, endPos);
        return walkDist <= (directDist * WALKABLE_DETOUR_FACTOR) + WALKABLE_DETOUR_MARGIN;
    }

    private static bool HasClearParabolicTrajectory
    (
        RcHeightfield solid,
        RcVec3f       start,
        RcVec3f       end,
        float         horizontalDist
    )
    {
        var totalTime = horizontalDist / WorldCharacterPhysics.MOVE_SPEED;

        if (totalTime <= 0f)
            return false;

        var stepLen = MathF.Min(solid.cs, solid.ch);
        var samples = Math.Max(3, (int)MathF.Ceiling((horizontalDist + MathF.Abs(end.Y - start.Y)) / stepLen));

        for (var i = 1; i < samples; ++i)
        {
            var u    = i / (float)samples;
            var t    = u * totalTime;
            var px   = start.X + ((end.X - start.X) * u);
            var pz   = start.Z + ((end.Z - start.Z) * u);
            var py   = start.Y + WorldCharacterPhysics.EvaluateJumpHeight(t);
            var ymin = py      + BODY_BOTTOM_CLEARANCE;
            var ymax = py      + WorldCharacterPhysics.CHARACTER_HEIGHT;

            if (HasSolidOverlap(solid, px, ymin, ymax, pz))
                return false;
        }

        return true;
    }

    private static bool HasSolidOverlap
    (
        RcHeightfield solid,
        float         x,
        float         ymin,
        float         ymax,
        float         z
    )
    {
        var w    = solid.width;
        var h    = solid.height;
        var orig = solid.bmin;
        var ix   = (int)MathF.Floor((x - orig.X) / solid.cs);
        var iz   = (int)MathF.Floor((z - orig.Z) / solid.cs);

        if (ix < 0  ||
            iz < 0  ||
            ix >= w ||
            iz >= h)
            return true;

        var spanIndex = solid.spans[ix + (iz * w)];

        while (spanIndex != 0)
        {
            ref var s     = ref solid.Span(spanIndex);
            var     symin = orig.Y + (s.smin * solid.ch);
            var     symax = orig.Y + (s.smax * solid.ch);

            if (ymin <= symax &&
                ymax >= symin)
                return true;

            spanIndex = s.next;
        }

        return false;
    }

    private static int Quantize
    (
        float value,
        float scale
    ) =>
        (int)MathF.Floor(value / scale);

    #region 常量

    private const float MIN_JUMP_HEIGHT = WorldCharacterPhysics.MAX_CLIMB_HEIGHT + 0.15f;

    private const float BODY_BOTTOM_CLEARANCE = 0.30f;

    private const float START_EDGE_INSET = 0.10f;

    private const float MIN_EDGE_LENGTH = 0.40f;

    private const float EDGE_SAMPLE_STEP = 0.60f;

    private const float MIN_SCAN_DIST = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

    private const float MAX_SCAN_DIST = 2.80f;

    private const float MAX_TAKEOFF_BACK_DIST = 2.00f;

    private const float TAKEOFF_SAFETY_MARGIN = 0.25f;

    private const float CLUSTER_SCALE = 1.0f;

    private const int WALKABLE_CHECK_MAX_POLYS = 24;

    private const float WALKABLE_DETOUR_FACTOR = 1.6f;

    private const float WALKABLE_DETOUR_MARGIN = 2.5f;

    #endregion
}
