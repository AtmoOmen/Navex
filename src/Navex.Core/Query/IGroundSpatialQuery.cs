using System.Numerics;
using Navex.Core.Data;

namespace Navex.Core.Query;

public interface IGroundSpatialQuery
{
    Vector3? FindNearestPoint
    (
        GroundNavData data,
        Vector3       point,
        Vector3       halfExtents
    );

    Vector3? FindNearestLandablePoint
    (
        GroundNavData data,
        Vector3       point,
        Vector3       halfExtents
    );

    Vector3? FindRandomPointAroundCircle
    (
        GroundNavData data,
        Vector3       center,
        float         maxRadius
    );

    bool IsPointOnMesh
    (
        GroundNavData data,
        Vector3       point,
        float         halfExtentY = 5f
    );

    bool IsPointLandable
    (
        GroundNavData data,
        Vector3       point,
        float         halfExtentY = 5f
    );

    bool IsConnected
    (
        GroundNavData data,
        Vector3       from,
        Vector3       to
    );

    bool HasLineOfSight
    (
        GroundNavData data,
        Vector3       from,
        Vector3       to
    );
}
