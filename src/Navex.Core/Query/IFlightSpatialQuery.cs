using System.Numerics;
using Navex.Core.Data;

namespace Navex.Core.Query;

public interface IFlightSpatialQuery
{
    Vector3? FindNearestOpenPoint
    (
        FlightNavData data,
        Vector3       point,
        Vector3       halfExtents
    );

    bool HasLineOfSight
    (
        FlightNavData data,
        Vector3       from,
        Vector3       to
    );

    bool IsConnected
    (
        FlightNavData data,
        Vector3       from,
        Vector3       to
    );

    bool IsPointInOpenSpace
    (
        FlightNavData data,
        Vector3       point
    );

    Vector3? FindAirPoint
    (
        FlightNavData data,
        Vector3       point,
        float         halfExtentXZ = 5f
    );

    Vector3? FindRandomPointAroundSphere
    (
        FlightNavData data,
        Vector3       center,
        float         maxRadius
    );

    bool IsOpenSky
    (
        FlightNavData data,
        Vector3       point
    );
}
