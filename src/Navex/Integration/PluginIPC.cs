using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin;
using Navex.Core.Navigation.Enums;
using Navex.Hosting;
using Navex.Runtime;

namespace Navex.Integration;

internal sealed class PluginIPC
(
    IDalamudPluginInterface pluginInterface,
    NavDataStore            dataStore,
    NavDataLoader           dataLoader,
    NavigationService       navigationService,
    NavigationPlanStore     planStore,
    NavigationMoveExecutor  moveExecutor
)
    : IPluginLifecycle
{
    private const string IPC_PREFIX = "Navex.";

    private const int MAX_EVENT_COUNT = 200;

    private readonly List<Action> unregisterActions = [];

    private readonly Lock eventLock = new();

    private readonly Queue<IPCEventRecord> recentEvents = new(MAX_EVENT_COUNT);

    private long totalCallCount;

    public bool CapturePollingQueries { get; set; }

    public long TotalCallCount =>
        Volatile.Read(ref totalCallCount);

    public void Start()
    {
        RegisterFunc("Nav.SessionEpoch",      () => TracePolling("Nav.SessionEpoch",      () => dataStore.SessionEpoch));
        RegisterFunc("Nav.IsReady",           () => TracePolling("Nav.IsReady",           () => dataLoader.IsReady));
        RegisterFunc("Nav.IsGroundReady",     () => TracePolling("Nav.IsGroundReady",     () => dataLoader.IsGroundReady));
        RegisterFunc("Nav.IsFlightReady",     () => TracePolling("Nav.IsFlightReady",     () => dataLoader.IsFlightReady));
        RegisterFunc("Nav.IsFlightSupported", () => TracePolling("Nav.IsFlightSupported", () => dataLoader.IsFlightSupported));
        RegisterFunc("Nav.IsBuilding",        () => TracePolling("Nav.IsBuilding",        () => dataLoader.IsBuilding));
        RegisterFunc("Nav.GroundProgress",    () => TracePolling("Nav.GroundProgress",    () => dataLoader.GroundLoadProgress));
        RegisterFunc("Nav.FlightProgress",    () => TracePolling("Nav.FlightProgress",    () => dataLoader.FlightLoadProgress));
        RegisterFunc("Nav.Reload",            () => TraceCall("Nav.Reload",  "cache=true",  () => dataLoader.Reload(true)));
        RegisterFunc("Nav.Rebuild",           () => TraceCall("Nav.Rebuild", "cache=false", () => dataLoader.Reload(false)));

        RegisterFunc
        (
            "Query.Ground.NearestPoint",
            (Vector3 p, Vector3 halfExtents) => TraceCall
                ("Query.Ground.NearestPoint", $"{p:f1}", () => navigationService.FindNearestGroundPoint(p, halfExtents))
        );
        RegisterFunc
        (
            "Query.Ground.Contains",
            (Vector3 p, float halfExtentY) => TraceCall
                ("Query.Ground.Contains", $"{p:f1}", () => navigationService.IsPointOnGroundMesh(p, halfExtentY))
        );
        RegisterFunc
        (
            "Query.Ground.IsConnected",
            (Vector3 from, Vector3 to) => TraceCall
                ("Query.Ground.IsConnected", $"{from:f1} -> {to:f1}", () => navigationService.IsGroundConnected(from, to))
        );
        RegisterFunc
        (
            "Query.Ground.HasLineOfSight",
            (Vector3 from, Vector3 to) => TraceCall
                ("Query.Ground.HasLineOfSight", $"{from:f1} -> {to:f1}", () => navigationService.HasGroundLineOfSight(from, to))
        );
        RegisterFunc
        (
            "Query.Ground.RandomPoint",
            (Vector3 center, float maxRadius) => TraceCall
                ("Query.Ground.RandomPoint", $"{center:f1} r={maxRadius:f1}", () => navigationService.FindRandomGroundPoint(center, maxRadius))
        );
        RegisterFunc
        (
            "Query.Ground.FloorPoint",
            (Vector3 p, float halfExtentXZ) => TraceCall
                ("Query.Ground.FloorPoint", $"{p:f1}", () => navigationService.FindPointOnFloor(p, halfExtentXZ))
        );

        RegisterFunc
        (
            "Query.Flight.NearestPoint",
            (Vector3 p, Vector3 halfExtents) => TraceCall
                ("Query.Flight.NearestPoint", $"{p:f1}", () => navigationService.FindNearestFlightPoint(p, halfExtents))
        );
        RegisterFunc
        (
            "Query.Flight.Contains",
            (Vector3 p) => TraceCall
                ("Query.Flight.Contains", $"{p:f1}", () => navigationService.IsPointInFlightSpace(p))
        );
        RegisterFunc
        (
            "Query.Flight.IsConnected",
            (Vector3 from, Vector3 to) => TraceCall
                ("Query.Flight.IsConnected", $"{from:f1} -> {to:f1}", () => navigationService.IsFlightReachable(from, to))
        );
        RegisterFunc
        (
            "Query.Flight.HasLineOfSight",
            (Vector3 from, Vector3 to) => TraceCall
                ("Query.Flight.HasLineOfSight", $"{from:f1} -> {to:f1}", () => navigationService.HasFlightLineOfSight(from, to))
        );
        RegisterFunc
        (
            "Query.Flight.RandomPoint",
            (Vector3 center, float maxRadius) => TraceCall
                ("Query.Flight.RandomPoint", $"{center:f1} r={maxRadius:f1}", () => navigationService.FindRandomFlightPoint(center, maxRadius))
        );
        RegisterFunc
        (
            "Query.Flight.AirPoint",
            (Vector3 p, float halfExtentXZ) => TraceCall
                ("Query.Flight.AirPoint", $"{p:f1}", () => navigationService.FindAirPoint(p, halfExtentXZ))
        );

        RegisterFunc
        (
            "Query.IsUnderwater",
            (Vector3 p) => TraceCall("Query.IsUnderwater", $"{p:f1}", () => navigationService.IsUnderWater(p))
        );
        RegisterFunc
        (
            "Query.IsOpenSky",
            (Vector3 p) => TraceCall("Query.IsOpenSky", $"{p:f1}", () => navigationService.IsOpenSky(p))
        );
        RegisterFunc
        (
            "Query.ResolveWorldXZ",
            (Vector2 xz) => TraceCall("Query.ResolveWorldXZ", $"{xz:f1}", () => navigationService.ResolveWorldXZ(xz))
        );
        RegisterFunc
        (
            "Query.ResolveFlag",
            () => TraceCall("Query.ResolveFlag", string.Empty, navigationService.ResolveFlag)
        );

        RegisterFunc
        (
            "Plan.Create",
            (Vector3 from, Vector3 to, int mode, float tolerance) => TraceCall
            (
                "Plan.Create",
                $"{from:f1} -> {to:f1} mode={(NavigationPlanMode)mode} tol={tolerance:f2}",
                () => CreatePlan(from, to, (NavigationPlanMode)mode, tolerance)
            )
        );
        RegisterFunc
        (
            "Plan.Cancel",
            (ulong planID) => TraceCall("Plan.Cancel", $"id={planID}", () => CancelPlan(planID))
        );
        RegisterFunc
        (
            "Plan.GetInfo",
            (ulong planID) => TracePolling("Plan.GetInfo", () => GetPlanInfo(planID))
        );
        RegisterAction<ulong>("Plan.Release", id => TraceAction("Plan.Release", $"id={id}", () => ReleasePlan(id)));

        RegisterFunc
        (
            "Move.Execute",
            (ulong planID) => TraceCall("Move.Execute", $"id={planID}", () => moveExecutor.ExecutePlan(planID))
        );
        RegisterFunc
        (
            "Move.To",
            (Vector3 dest, int mode, float tolerance) => TraceCall
            (
                "Move.To",
                $"{dest:f1} mode={(NavigationPlanMode)mode} tol={tolerance:f2}",
                () => moveExecutor.MoveTo(dest, (NavigationPlanMode)mode, tolerance)
            )
        );
        RegisterFunc("Move.CurrentPlanID", () => TracePolling("Move.CurrentPlanID", () => moveExecutor.CurrentPlanID));
        RegisterAction("Move.Stop", () => TraceAction("Move.Stop",                     string.Empty,       moveExecutor.Stop));
        RegisterAction<bool>("Move.SetPaused", paused => TraceAction("Move.SetPaused", $"paused={paused}", () => moveExecutor.SetPaused(paused)));
    }

    public void Stop()
    {
        foreach (var action in unregisterActions)
            action();

        unregisterActions.Clear();
    }

    public IPCEventRecord[] GetRecentEvents()
    {
        lock (eventLock)
        {
            return [.. recentEvents];
        }
    }

    public void ClearEvents()
    {
        lock (eventLock)
        {
            recentEvents.Clear();
        }
    }

    private ulong CreatePlan
    (
        Vector3            from,
        Vector3            to,
        NavigationPlanMode mode,
        float              tolerance
    )
    {
        if (!navigationService.HasNavData)
            return 0UL;

        var cancelSource = new CancellationTokenSource();
        var planID       = planStore.CreatePending(cancelSource, to, out var epoch);

        _ = RunPlanAsync(planID, epoch, from, to, mode, tolerance, cancelSource.Token);
        return planID;
    }

    private async Task RunPlanAsync
    (
        ulong              planID,
        long               epoch,
        Vector3            from,
        Vector3            to,
        NavigationPlanMode mode,
        float              tolerance,
        CancellationToken  cancel
    )
    {
        try
        {
            var path = await navigationService.PlanAsync(from, to, mode, tolerance, cancel).ConfigureAwait(false);
            planStore.CompletePlanning(planID, epoch, path);
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        catch (Exception)
        {
            planStore.FailPlanning(planID, epoch);
        }
    }

    private bool CancelPlan
    (
        ulong planID
    )
    {
        var canceled = planStore.TryCancel(planID, out var wasExecuting);

        if (wasExecuting &&
            moveExecutor.CurrentPlanID == planID)
            moveExecutor.Stop();

        return canceled;
    }

    private void ReleasePlan
    (
        ulong planID
    )
    {
        if (moveExecutor.CurrentPlanID == planID)
            moveExecutor.Stop();

        planStore.Release(planID);
    }

    private (int State, int PathStatus, int CurrentStep, int TotalSteps, int CurrentAction, Vector3? Destination, List<Vector3> Waypoints) GetPlanInfo
    (
        ulong planID
    )
    {
        var info = planStore.GetInfo(planID);
        return
            (
                (int)info.State,
                info.PathStatus.HasValue ?
                    (int)info.PathStatus.Value :
                    -1,
                info.CurrentStep,
                info.TotalSteps,
                info.CurrentAction.HasValue ?
                    (int)info.CurrentAction.Value :
                    -1,
                info.Destination,
                info.Waypoints
            );
    }

    private TResult TracePolling<TResult>
    (
        string        method,
        Func<TResult> action
    )
    {
        Interlocked.Increment(ref totalCallCount);

        if (!CapturePollingQueries)
            return action();

        var startTicks = Stopwatch.GetTimestamp();
        var result     = action();
        AppendEvent(method, result?.ToString() ?? "null", startTicks, true);
        return result;
    }

    private TResult TraceCall<TResult>
    (
        string        method,
        string        summary,
        Func<TResult> action
    )
    {
        Interlocked.Increment(ref totalCallCount);
        var startTicks = Stopwatch.GetTimestamp();

        try
        {
            var result = action();
            AppendEvent(method, summary, startTicks, true);
            return result;
        }
        catch (Exception ex)
        {
            AppendEvent(method, $"{summary} | 异常: {ex.Message}", startTicks, false);
            throw;
        }
    }

    private void TraceAction
    (
        string method,
        string summary,
        Action action
    )
    {
        Interlocked.Increment(ref totalCallCount);
        var startTicks = Stopwatch.GetTimestamp();

        try
        {
            action();
            AppendEvent(method, summary, startTicks, true);
        }
        catch (Exception ex)
        {
            AppendEvent(method, $"{summary} | 异常: {ex.Message}", startTicks, false);
            throw;
        }
    }

    private void AppendEvent
    (
        string method,
        string summary,
        long   startTicks,
        bool   succeeded
    )
    {
        var record = new IPCEventRecord
        (
            DateTime.Now,
            method,
            summary,
            Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds,
            succeeded
        );

        lock (eventLock)
        {
            if (recentEvents.Count >= MAX_EVENT_COUNT)
                recentEvents.Dequeue();

            recentEvents.Enqueue(record);
        }
    }

    private void RegisterFunc<TRet>
    (
        string     name,
        Func<TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<TRet>(IPC_PREFIX + name);
        provider.RegisterFunc(func);
        unregisterActions.Add(provider.UnregisterFunc);
    }

    private void RegisterFunc<TRet, T1>
    (
        string         name,
        Func<T1, TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, TRet>(IPC_PREFIX + name);
        provider.RegisterFunc(func);
        unregisterActions.Add(provider.UnregisterFunc);
    }

    private void RegisterFunc<TRet, T1, T2>
    (
        string             name,
        Func<T1, T2, TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, T2, TRet>(IPC_PREFIX + name);
        provider.RegisterFunc(func);
        unregisterActions.Add(provider.UnregisterFunc);
    }

    private void RegisterFunc<TRet, T1, T2, T3>
    (
        string                 name,
        Func<T1, T2, T3, TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, T2, T3, TRet>(IPC_PREFIX + name);
        provider.RegisterFunc(func);
        unregisterActions.Add(provider.UnregisterFunc);
    }

    private void RegisterFunc<TRet, T1, T2, T3, T4>
    (
        string                     name,
        Func<T1, T2, T3, T4, TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, T2, T3, T4, TRet>(IPC_PREFIX + name);
        provider.RegisterFunc(func);
        unregisterActions.Add(provider.UnregisterFunc);
    }

    private void RegisterAction
    (
        string name,
        Action action
    )
    {
        var provider = pluginInterface.GetIpcProvider<object>(IPC_PREFIX + name);
        provider.RegisterAction(action);
        unregisterActions.Add(provider.UnregisterAction);
    }

    private void RegisterAction<T1>
    (
        string     name,
        Action<T1> action
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, object>(IPC_PREFIX + name);
        provider.RegisterAction(action);
        unregisterActions.Add(provider.UnregisterAction);
    }
}
