using Navex.Core.Data;
using Navex.Core.Plan;
using Navex.Core.Query;

namespace Navex.Runtime;

public sealed class NavigationService
(
    NavDataStore   store,
    IGroundPlanner groundPlanner,
    IFlightPlanner flightPlanner,
    IHybridPlanner hybridPlanner
)
    : IDisposable
{
    private readonly Lock cancelLock = new();

    private CancellationTokenSource cancelSource = new();
    private int                     activeQueryCount;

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
