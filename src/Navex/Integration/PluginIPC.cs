using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;
using Navex.Hosting;
using Navex.Runtime;

namespace Navex.Integration;

internal sealed class PluginIPC
(
    IDalamudPluginInterface pluginInterface,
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
        RegisterFunc("Mesh.IsReady",            () => TracePolling("Mesh.IsReady",            () => dataLoader.IsReady));
        RegisterFunc("Mesh.IsGroundReady",      () => TracePolling("Mesh.IsGroundReady",      () => dataLoader.IsGroundReady));
        RegisterFunc("Mesh.IsFlightReady",      () => TracePolling("Mesh.IsFlightReady",      () => dataLoader.IsFlightReady));
        RegisterFunc("Mesh.GroundLoadProgress", () => TracePolling("Mesh.GroundLoadProgress", () => dataLoader.GroundLoadProgress));
        RegisterFunc("Mesh.FlightLoadProgress", () => TracePolling("Mesh.FlightLoadProgress", () => dataLoader.FlightLoadProgress));
        RegisterFunc("Mesh.Reload",             () => TraceCall("Mesh.Reload",  "cache=true",  () => dataLoader.Reload(true)));
        RegisterFunc("Mesh.Rebuild",            () => TraceCall("Mesh.Rebuild", "cache=false", () => dataLoader.Reload(false)));

        RegisterFunc
        (
            "Query.Mesh.NearestPoint",
            (Vector3 p, Vector3 halfExtents) => TraceCall
                ("Query.Mesh.NearestPoint", $"{p:f1}", () => navigationService.FindNearestGroundPoint(p, halfExtents))
        );
        RegisterFunc
        (
            "Query.Mesh.Contains",
            (Vector3 p, float halfExtentY) => TraceCall("Query.Mesh.Contains", $"{p:f1}", () => navigationService.IsPointOnGroundMesh(p, halfExtentY))
        );
        RegisterFunc
        (
            "Query.Mesh.FloorPoint",
            (Vector3 p, float halfExtentXZ) => TraceCall("Query.Mesh.FloorPoint", $"{p:f1}", () => navigationService.FindPointOnFloor(p, halfExtentXZ))
        );
        RegisterFunc
        (
            "Query.Volume.NearestPoint",
            (Vector3 p, Vector3 halfExtents) => TraceCall
                ("Query.Volume.NearestPoint", $"{p:f1}", () => navigationService.FindNearestFlightPoint(p, halfExtents))
        );
        RegisterFunc
        (
            "Query.Volume.IsReachable",
            (Vector3 from, Vector3 to) => TraceCall("Query.Volume.IsReachable", $"{from:f1} -> {to:f1}", () => navigationService.IsFlightReachable(from, to))
        );
        RegisterFunc
        (
            "Query.IsUnderWater",
            (Vector3 p) => TraceCall("Query.IsUnderWater", $"{p:f1}", () => navigationService.IsUnderWater(p))
        );
        RegisterFunc
        (
            "Query.FlagPoint",
            () => TraceCall
            (
                "Query.FlagPoint",
                string.Empty,
                () => navigationService.TryResolveFlagPoint(out var position) == NavigationService.FlagResolveStatus.Success ?
                          position :
                          (Vector3?)null
            )
        );

        RegisterFunc
        (
            "Plan.Path",
            (Vector3 from, Vector3 to, bool fly, float tolerance, CancellationToken cancel) => PlanPathAsync(from, to, fly, tolerance, cancel)
        );
        RegisterAction<ulong>("Plan.Release", id => TraceAction("Plan.Release", $"id={id}",   () => planStore.Release(id)));
        RegisterAction("Plan.CancelAll", () => TraceAction("Plan.CancelAll",    string.Empty, navigationService.CancelAll));

        RegisterFunc
        (
            "Move.To",
            (Vector3 dest, bool fly, float tolerance) => TraceCall
                ("Move.To", $"{dest:f1} fly={fly} tol={tolerance:f2}", () => moveExecutor.MoveTo(dest, fly, tolerance))
        );
        RegisterFunc
        (
            "Move.ToFlag",
            (bool fly, float tolerance) => TraceCall("Move.ToFlag", $"fly={fly} tol={tolerance:f2}", () => MoveToFlag(fly, tolerance))
        );
        RegisterFunc
        (
            "Move.Execute",
            (ulong planID) => TraceCall("Move.Execute", $"id={planID}", () => moveExecutor.ExecutePlan(planID))
        );
        RegisterAction("Move.Stop", () => TraceAction("Move.Stop", string.Empty, moveExecutor.Stop));
        RegisterFunc("Move.IsBusy",   () => TracePolling("Move.IsBusy",   () => moveExecutor.IsBusy));
        RegisterFunc("Move.GetState", () => TracePolling("Move.GetState", () => (int)moveExecutor.GetState()));
        RegisterAction<bool>("Move.SetPaused", paused => TraceAction("Move.SetPaused", $"paused={paused}", () => moveExecutor.MovementAllowed = !paused));
        RegisterFunc("Move.GetWaypoints", () => TracePolling("Move.GetWaypoints", () => moveExecutor.Waypoints));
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

    private bool MoveToFlag
    (
        bool  fly,
        float tolerance
    ) =>
        navigationService.TryResolveFlagPoint(out var destination, fly, tolerance) == NavigationService.FlagResolveStatus.Success &&
        moveExecutor.MoveTo(destination, fly, tolerance);

    private async Task<(int Status, ulong PlanID, List<Vector3> Waypoints)> PlanPathAsync
    (
        Vector3           from,
        Vector3           to,
        bool              fly,
        float             tolerance,
        CancellationToken cancel
    )
    {
        var startTicks = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref totalCallCount);

        if (!navigationService.HasNavData)
        {
            AppendEvent("Plan.Path", $"{from:f1} -> {to:f1} (无导航数据)", startTicks, false);
            return ((int)PathfindStatus.Failed, 0UL, []);
        }

        NavigationPath path;

        try
        {
            path = await navigationService.PlanHybridAsync
                   (
                       new(from, to, fly, MathF.Max(0f, tolerance)),
                       cancel
                   );
        }
        catch (TimeoutException)
        {
            AppendEvent("Plan.Path", $"{from:f1} -> {to:f1} (算路超时)", startTicks, false);
            return ((int)PathfindStatus.Failed, 0UL, []);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            AppendEvent("Plan.Path", $"{from:f1} -> {to:f1} (算路已取消)", startTicks, false);
            return ((int)PathfindStatus.Failed, 0UL, []);
        }

        var planID = path.Succeeded ?
                         planStore.Store(path) :
                         0UL;
        var waypoints = new List<Vector3>(path.Steps.Count);

        foreach (var step in path.Steps)
            waypoints.Add(step.End);

        AppendEvent
        (
            "Plan.Path",
            $"{from:f1} -> {to:f1} fly={fly} => {path.Status} ({waypoints.Count} 步)",
            startTicks,
            path.Succeeded
        );

        return ((int)path.Status, planID, waypoints);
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

    private void RegisterFunc<TRet, T1, T2, T3, T4, T5>
    (
        string                         name,
        Func<T1, T2, T3, T4, T5, TRet> func
    )
    {
        var provider = pluginInterface.GetIpcProvider<T1, T2, T3, T4, T5, TRet>(IPC_PREFIX + name);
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
