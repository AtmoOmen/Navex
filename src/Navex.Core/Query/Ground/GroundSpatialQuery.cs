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
    private static readonly DtQueryDefaultFilter GroundAndWaterFilter = new
    (
        (int)(NavmeshPolyFlags.Ground | NavmeshPolyFlags.Water),
        (int)NavmeshPolyFlags.Unreachable,
        []
    );

    private static readonly DtQueryDefaultFilter LandableFilter = new
    (
        (int)(NavmeshPolyFlags.Ground      | NavmeshPolyFlags.Water),
        (int)(NavmeshPolyFlags.Unreachable | NavmeshPolyFlags.Unlandable),
        []
    );

    public Vector3? FindNearestPoint
    (
        GroundNavData data,
        Vector3       point,
        Vector3       halfExtents
    ) =>
        FindNearestPoint(data, point, halfExtents, GroundAndWaterFilter);

    public Vector3? FindNearestLandablePoint
    (
        GroundNavData data,
        Vector3       point,
        Vector3       halfExtents
    ) =>
        FindNearestPoint(data, point, halfExtents, LandableFilter);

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
            GroundAndWaterFilter,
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
            GroundAndWaterFilter,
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
    ) =>
        IsPointOnMesh(data, point, halfExtentY, GroundAndWaterFilter);

    public bool IsPointLandable
    (
        GroundNavData data,
        Vector3       point,
        float         halfExtentY = 5f
    ) =>
        IsPointOnMesh(data, point, halfExtentY, LandableFilter);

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
            GroundAndWaterFilter,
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
            GroundAndWaterFilter,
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
            GroundAndWaterFilter,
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
            GroundAndWaterFilter,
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
            GroundAndWaterFilter,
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

    private static Vector3? FindNearestPoint
    (
        GroundNavData        data,
        Vector3              point,
        Vector3              halfExtents,
        DtQueryDefaultFilter filter
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var status = query.FindNearestPoly
        (
            point.ToRecast(),
            halfExtents.ToRecast(),
            filter,
            out var nearestRef,
            out var nearestPt,
            out _
        );

        return status.Succeeded() && nearestRef != 0 ?
                   nearestPt.ToSystem() :
                   null;
    }

    private static bool IsPointOnMesh
    (
        GroundNavData        data,
        Vector3              point,
        float                halfExtentY,
        DtQueryDefaultFilter filter
    )
    {
        ArgumentNullException.ThrowIfNull(data);

        var query = new DtNavMeshQuery(data.Mesh);
        var status = query.FindNearestPoly
        (
            point.ToRecast(),
            new(0.25f, halfExtentY, 0.25f),
            filter,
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
}
