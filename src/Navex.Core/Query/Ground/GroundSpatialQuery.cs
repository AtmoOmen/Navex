using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Extensions;
using Navex.Core.World;

namespace Navex.Core.Query.Ground;

public sealed class GroundSpatialQuery : IGroundSpatialQuery
{
    private static readonly DtQueryDefaultFilter GroundOnlyFilter = new
    (
        (int)NavmeshPolyFlags.Ground,
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    public Vector3? FindNearestPoint
    (
        GroundNavData data,
        Vector3       point,
        Vector3       halfExtents
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var status = query.FindNearestPoly
        (
            point.ToRecast(),
            halfExtents.ToRecast(),
            GroundOnlyFilter,
            out var nearestRef,
            out var nearestPt,
            out _
        );

        return status.Succeeded() && nearestRef != 0 ?
                   nearestPt.ToSystem() :
                   null;
    }

    public Vector3? FindPointOnFloor
    (
        GroundNavData data,
        Vector3       point,
        float         halfExtentXZ = 5f
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var clampedMaxY = float.IsFinite(point.Y) && point.Y < WorldBounds.MAX ?
                              Math.Clamp(point.Y + 0.5f, WorldBounds.MIN, WorldBounds.MAX) :
                              WorldBounds.MAX;
        var centerY = (WorldBounds.MIN + clampedMaxY) * 0.5f;
        var halfY   = MathF.Max(1f, (clampedMaxY - WorldBounds.MIN) * 0.5f);

        var polys = new long[512];
        var status = query.QueryPolygons
        (
            new(point.X, centerY, point.Z),
            new(halfExtentXZ, halfY, halfExtentXZ),
            GroundOnlyFilter,
            polys,
            out var polyCount,
            polys.Length
        );

        if (status.Failed() ||
            polyCount == 0)
            return null;

        var probeY        = Math.Clamp(point.Y, WorldBounds.MIN, WorldBounds.MAX);
        var probe         = new RcVec3f(point.X, probeY, point.Z);
        var foundOver     = false;
        var bestOverY     = float.NegativeInfinity;
        var bestOverPoint = Vector3.Zero;

        var foundNear      = false;
        var bestNearDistSq = float.MaxValue;
        var bestNearY      = float.NegativeInfinity;
        var bestNearPoint  = Vector3.Zero;

        for (var i = 0; i < polyCount; ++i)
        {
            var polyRef = polys[i];

            if (query.ClosestPointOnPoly(polyRef, probe, out var closest, out var posOverPoly).Failed())
                continue;

            if (query.GetPolyHeight(polyRef, closest, out var exactY).Succeeded())
                closest.Y = exactY;

            if (closest.Y > clampedMaxY)
                continue;

            var candidate = closest.ToSystem();

            if (posOverPoly)
            {
                if (!foundOver ||
                    candidate.Y > bestOverY)
                {
                    foundOver     = true;
                    bestOverY     = candidate.Y;
                    bestOverPoint = candidate;
                }

                continue;
            }

            var dx     = candidate.X - point.X;
            var dz     = candidate.Z - point.Z;
            var distSq = (dx * dx)   + (dz * dz);

            if (!foundNear                      ||
                distSq < bestNearDistSq - 0.01f ||
                (MathF.Abs(distSq - bestNearDistSq) <= 0.01f && candidate.Y > bestNearY))
            {
                foundNear      = true;
                bestNearDistSq = distSq;
                bestNearY      = candidate.Y;
                bestNearPoint  = candidate;
            }
        }

        if (foundOver)
            return bestOverPoint;

        return foundNear ?
                   bestNearPoint :
                   null;
    }

    public Vector3? FindRandomPointAroundCircle
    (
        GroundNavData data,
        Vector3       center,
        float         maxRadius
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var findCenter = query.FindNearestPoly
        (
            center.ToRecast(),
            new(5f, 10f, 5f),
            GroundOnlyFilter,
            out var startRef,
            out var startPos,
            out _
        );

        if (findCenter.Failed() ||
            startRef == 0)
            return null;

        var rand = new RcRand();
        var status = query.FindRandomPointAroundCircle
        (
            startRef,
            startPos,
            MathF.Max(0.1f, maxRadius),
            GroundOnlyFilter,
            rand,
            out var randomRef,
            out var randomPt
        );

        return status.Succeeded() && randomRef != 0 ?
                   randomPt.ToSystem() :
                   null;
    }

    public bool IsPointOnMesh
    (
        GroundNavData data,
        Vector3       point,
        float         halfExtentY = 5f
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var status = query.FindNearestPoly
        (
            point.ToRecast(),
            new(0.25f, halfExtentY, 0.25f),
            GroundOnlyFilter,
            out var polyRef,
            out var nearestPt,
            out _
        );

        if (status.Failed() ||
            polyRef == 0)
            return false;

        var nearest = nearestPt.ToSystem();
        var dx      = nearest.X - point.X;
        var dz      = nearest.Z - point.Z;
        return (dx * dx) + (dz * dz)          <= 0.35f * 0.35f &&
               MathF.Abs(nearest.Y - point.Y) <= halfExtentY;
    }

    public bool IsConnected
    (
        GroundNavData data,
        Vector3       from,
        Vector3       to
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        if (!from.IsFinite() ||
            !to.IsFinite())
            return false;

        var query         = new DtNavMeshQuery(data.Mesh);
        var searchExtents = new RcVec3f(2f, 5f, 2f);

        var fromStatus = query.FindNearestPoly
        (
            from.ToRecast(),
            searchExtents,
            GroundOnlyFilter,
            out var fromRef,
            out _,
            out _
        );

        if (fromStatus.Failed() ||
            fromRef == 0)
            return false;

        var toStatus = query.FindNearestPoly
        (
            to.ToRecast(),
            searchExtents,
            GroundOnlyFilter,
            out var toRef,
            out _,
            out _
        );

        if (toStatus.Failed() ||
            toRef == 0)
            return false;

        return fromRef == toRef ||
               data.Connectivity.AreConnected(fromRef, toRef);
    }

    public bool HasLineOfSight
    (
        GroundNavData data,
        Vector3       from,
        Vector3       to
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        if (!from.IsFinite() ||
            !to.IsFinite())
            return false;

        var query         = new DtNavMeshQuery(data.Mesh);
        var searchExtents = new RcVec3f(1f, 5f, 1f);

        var fromStatus = query.FindNearestPoly
        (
            from.ToRecast(),
            searchExtents,
            GroundOnlyFilter,
            out var fromRef,
            out var startPos,
            out _
        );

        if (fromStatus.Failed() ||
            fromRef == 0)
            return false;

        var toStatus = query.FindNearestPoly
        (
            to.ToRecast(),
            searchExtents,
            GroundOnlyFilter,
            out var toRef,
            out var endPos,
            out _
        );

        if (toStatus.Failed() ||
            toRef == 0)
            return false;

        if (fromRef == toRef)
            return true;

        Span<long> path = stackalloc long[256];
        var rayStatus = query.Raycast
        (
            fromRef,
            startPos,
            endPos,
            GroundOnlyFilter,
            out var t,
            out _,
            path,
            out var pathCount,
            path.Length
        );

        if (rayStatus.Failed() ||
            t         < 1f     ||
            pathCount <= 0)
            return false;

        return path[pathCount - 1] == toRef;
    }
}
