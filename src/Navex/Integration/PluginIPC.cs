using System.Numerics;
using Dalamud.Plugin;
using Navex.Core.Navigation.Enums;
using Navex.Core.Query;
using Navex.Game;
using Navex.Hosting;
using Navex.Runtime;

namespace Navex.Integration;

internal sealed class PluginIPC
(
    IDalamudPluginInterface pluginInterface,
    NavDataStore            dataStore,
    NavDataLoader           dataLoader,
    NavigationService       navigationService,
    IGroundSpatialQuery     groundQuery,
    IFlightSpatialQuery     flightQuery,
    NavigationPlanStore     planStore,
    NavigationMoveExecutor  moveExecutor,
    GameWorldState          worldState
)
    : IPluginLifecycle
{
    private const string IPC_PREFIX = "Navex.";

    private readonly List<Action> unregisterActions = [];

    public void Start()
    {
        RegisterFunc("Mesh.IsReady",        () => dataLoader.IsGroundReady);
        RegisterFunc("Mesh.IsFlightReady",  () => dataLoader.IsFlightReady);
        RegisterFunc("Mesh.BuildProgress",  () => dataLoader.GroundLoadProgress);
        RegisterFunc("Mesh.FlightProgress", () => dataLoader.FlightLoadProgress);
        RegisterFunc("Mesh.Reload",         () => dataLoader.Reload(true));
        RegisterFunc("Mesh.Rebuild",        () => dataLoader.Reload(false));

        RegisterFunc
        (
            "Query.Mesh.NearestPoint",
            (Vector3 p, Vector3 halfExtents, bool _) =>
                dataStore.Current?.Ground is { } ground ?
                    groundQuery.FindNearestPoint(ground, p, halfExtents) :
                    null
        );
        RegisterFunc
        (
            "Query.Mesh.Contains",
            (Vector3 p, Vector3 halfExtents, bool _) =>
                dataStore.Current?.Ground is { } ground &&
                groundQuery.IsPointOnMesh(ground, p, halfExtents.Y)
        );
        RegisterFunc
        (
            "Query.Mesh.FloorPoint",
            (Vector3 p, float halfExtentXZ, bool _) =>
                dataStore.Current?.Ground is { } ground ?
                    groundQuery.FindPointOnFloor(ground, p, halfExtentXZ) :
                    null
        );

        RegisterFunc
        (
            "Query.Volume.NearestPoint",
            (Vector3 p, Vector3 halfExtents, bool _) =>
                dataStore.Current?.Flight is { } flight ?
                    flightQuery.FindNearestOpenPoint(flight, p, halfExtents) :
                    null
        );
        RegisterFunc
        (
            "Query.Volume.IsReachable",
            (Vector3 from, Vector3 to) =>
                dataStore.Current?.Flight is { } flight &&
                flightQuery.IsConnected(flight, from, to)
        );
        RegisterFunc
        (
            "Query.FlagPoint",
            FindFlagPoint
        );

        RegisterFunc
        (
            "Plan.Path",
            (Vector3 from, Vector3 to, bool fly, float tolerance, CancellationToken cancel) =>
                PlanPathAsync(from, to, fly, tolerance, cancel)
        );
        RegisterAction<ulong>("Plan.Release", planStore.Release);
        RegisterAction("Plan.CancelAll", navigationService.CancelAll);

        RegisterFunc("Move.To",      (Vector3 dest, bool  fly, float tolerance) => moveExecutor.MoveTo(dest, fly, tolerance));
        RegisterFunc("Move.ToFlag",  (bool    fly,  float tolerance) => moveExecutor.MoveToFlag(fly, tolerance));
        RegisterFunc("Move.Execute", (ulong   planID) => moveExecutor.ExecutePlan(planID));
        RegisterAction("Move.Stop", moveExecutor.Stop);
        RegisterFunc("Move.IsBusy",   () => moveExecutor.IsBusy);
        RegisterFunc("Move.GetState", () => (int)moveExecutor.GetState());
        RegisterAction<bool>("Move.SetPaused", paused => moveExecutor.MovementAllowed = !paused);
        RegisterFunc("Move.GetWaypoints", () => moveExecutor.Waypoints);
    }

    public void Stop()
    {
        foreach (var action in unregisterActions)
        {
            action();
        }

        unregisterActions.Clear();
    }

    private Vector3? FindFlagPoint()
    {
        if (!worldState.TryGetFlagMarker(out _, out var marker))
        {
            return null;
        }

        return dataStore.Current?.Ground is { } ground ?
                   groundQuery.FindPointOnFloor(ground, marker) ?? marker :
                   marker;
    }

    private async Task<(int Status, ulong PlanID, List<Vector3> Waypoints)> PlanPathAsync
    (
        Vector3           from,
        Vector3           to,
        bool              fly,
        float             tolerance,
        CancellationToken cancel
    )
    {
        if (dataStore.Current == null)
        {
            return ((int)PathfindStatus.Failed, 0UL, []);
        }

        var path = await navigationService.PlanHybridAsync
                   (
                       new(from, to, fly, MathF.Max(0f, tolerance)),
                       cancel
                   );

        var planID = path.Succeeded ?
                         planStore.Store(path) :
                         0UL;
        var waypoints = new List<Vector3>(path.Steps.Count);

        foreach (var step in path.Steps)
        {
            waypoints.Add(step.End);
        }

        return ((int)path.Status, planID, waypoints);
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
