using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Extensions;

namespace Navex.Core.Query.Ground;

public sealed class GroundSpatialQuery : IGroundSpatialQuery
{
    private static readonly DtQueryDefaultFilter GroundOnlyFilter = new
    (
        (int)NavmeshPolyFlags.Ground,
        (int)NavmeshPolyFlags.Unreachable,
        null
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

        var query   = new DtNavMeshQuery(data.Mesh);
        var recastP = point.ToRecast();

        if (TryFindOnFloor(query, recastP, new(halfExtentXZ, 5f, halfExtentXZ), out var localHit))
        {
            return localHit;
        }

        return TryFindOnFloor(query, recastP, new(halfExtentXZ, 256f, halfExtentXZ), out var wideHit) ?
                   wideHit :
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
        {
            return null;
        }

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
        {
            return false;
        }

        var nearest = nearestPt.ToSystem();
        var dx      = nearest.X - point.X;
        var dz      = nearest.Z - point.Z;
        return (dx * dx) + (dz * dz)          <= 0.35f * 0.35f &&
               MathF.Abs(nearest.Y - point.Y) <= halfExtentY;
    }

    private static bool TryFindOnFloor
    (
        DtNavMeshQuery query,
        RcVec3f        point,
        RcVec3f        halfExtents,
        out Vector3    result
    )
    {
        result = default;

        var status = query.FindNearestPoly
        (
            point,
            halfExtents,
            GroundOnlyFilter,
            out var polyRef,
            out var nearestPt,
            out _
        );

        if (status.Failed() ||
            polyRef == 0)
        {
            return false;
        }

        if (query.GetPolyHeight(polyRef, nearestPt, out var height).Succeeded())
        {
            nearestPt.Y = height;
        }

        result = nearestPt.ToSystem();
        return true;
    }
}
