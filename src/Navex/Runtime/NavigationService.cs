using System.Numerics;
using Navex.Core.Data;
using Navex.Core.Plan;
using Navex.Core.Query;
using Navex.Game;

namespace Navex.Runtime;

public sealed class NavigationService
(
    NavDataStore        store,
    IGroundPlanner      groundPlanner,
    IFlightPlanner      flightPlanner,
    IHybridPlanner      hybridPlanner,
    IGroundSpatialQuery groundQuery,
    IFlightSpatialQuery flightQuery,
    IHybridSpatialQuery hybridQuery,
    GameWorldState      worldState,
    GameControlService  gameControl
)
    : IDisposable
{
    public enum FlagResolveStatus
    {
        Success,

        NoFlag,

        DifferentTerritory,

        NavDataNotReady,

        Unresolvable
    }

    private readonly Lock cancelLock = new();

    private CancellationTokenSource cancelSource = new();
    private int                     activeQueryCount;

    public bool HasNavData =>
        store.Current != null;

    public bool HasActiveQueries =>
        Volatile.Read(ref activeQueryCount) > 0;

    public int ActiveQueryCount =>
        Volatile.Read(ref activeQueryCount);

    public void Dispose()
    {
        CancelAll();
        cancelSource.Dispose();
    }

    public void CancelAll()
    {
        CancellationTokenSource previous;

        lock (cancelLock)
        {
            previous     = cancelSource;
            cancelSource = new();
        }

        previous.Cancel();
        previous.Dispose();
    }

    public Vector3? FindNearestGroundPoint
    (
        Vector3 point,
        Vector3 halfExtents
    ) =>
        store.Current?.Ground is { } ground ?
            groundQuery.FindNearestPoint(ground, point, halfExtents) :
            null;

    public bool IsPointOnGroundMesh
    (
        Vector3 point,
        float   halfExtentY
    ) =>
        store.Current?.Ground is { } ground &&
        groundQuery.IsPointOnMesh(ground, point, halfExtentY);

    public Vector3? FindPointOnFloor
    (
        Vector3 point,
        float   halfExtentXZ = 5f
    ) =>
        store.Current?.Ground is { } ground ?
            groundQuery.FindPointOnFloor(ground, point, halfExtentXZ) :
            null;

    public Vector3? FindNearestFlightPoint
    (
        Vector3 point,
        Vector3 halfExtents
    ) =>
        store.Current?.Flight is { } flight ?
            flightQuery.FindNearestOpenPoint(flight, point, halfExtents) :
            null;

    public bool IsUnderWater
    (
        Vector3 position
    ) =>
        store.Current?.Ground?.DiveLayer.IsUnderwater(position) == true;

    public bool IsFlightReachable
    (
        Vector3 from,
        Vector3 to
    ) =>
        store.Current?.Flight is { } flight &&
        flightQuery.IsConnected(flight, from, to);

    public FlagResolveStatus TryResolveFlagPoint
    (
        out Vector3 position,
        bool        preferFlight    = false,
        float       minSearchRadius = 5f
    )
    {
        position = default;

        if (!worldState.TryGetFlagMarker(out var marker))
            return FlagResolveStatus.NoFlag;

        if (marker.TerritoryID != worldState.CurrentTerritoryID)
            return FlagResolveStatus.DifferentTerritory;

        if (store.Current is not { } navData)
            return FlagResolveStatus.NavDataNotReady;

        var isRefUnderwater = navData.Ground?.DiveLayer.IsUnderwater(worldState.ReferencePosition) == true;
        var useFlight = (isRefUnderwater || (preferFlight && gameControl.IsFlightZoneAllowed())) &&
                        navData.Flight != null;

        if (navData.Ground == null &&
            !useFlight)
            return FlagResolveStatus.NavDataNotReady;

        var resolved = hybridQuery.ResolveMapPoint
        (
            navData,
            new(marker.Position, worldState.ReferencePosition, useFlight, minSearchRadius)
        );

        if (resolved is not { } validPosition)
            return FlagResolveStatus.Unresolvable;

        position = validPosition;
        return FlagResolveStatus.Success;
    }

    public Task<NavigationPath> PlanGroundAsync
    (
        GroundQueryRequest request,
        CancellationToken  cancel = default
    ) =>
        RunQueryAsync
        (
            (data, token) =>
                data.Ground is { } ground ?
                    groundPlanner.Plan(ground, data.Links, request, token) :
                    throw new InvalidOperationException("地面导航数据尚未就绪"),
            cancel
        );

    public Task<NavigationPath> PlanFlightAsync
    (
        FlightQueryRequest request,
        CancellationToken  cancel = default
    ) =>
        RunQueryAsync
        (
            (data, token) =>
                data.Flight is { } flight ?
                    flightPlanner.Plan(flight, request, token) :
                    throw new InvalidOperationException("飞行导航数据尚未就绪"),
            cancel
        );

    public Task<NavigationPath> PlanHybridAsync
    (
        HybridQueryRequest request,
        CancellationToken  cancel = default
    ) =>
        RunQueryAsync
        (
            (data, token) => hybridPlanner.Plan(data, request, token),
            cancel
        );

    private Task<NavigationPath> RunQueryAsync
    (
        Func<NavData, CancellationToken, NavigationPath> execute,
        CancellationToken                                externalCancel
    )
    {
        var                     snapshot = store.Current ?? throw new InvalidOperationException("导航数据尚未就绪");
        CancellationTokenSource linked;

        lock (cancelLock)
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancelSource.Token, externalCancel);
        }

        Interlocked.Increment(ref activeQueryCount);

        return Task.Run
        (
            () =>
            {
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    return execute(snapshot, linked.Token);
                }
                finally
                {
                    linked.Dispose();
                    Interlocked.Decrement(ref activeQueryCount);
                }
            },
            linked.Token
        );
    }
}
