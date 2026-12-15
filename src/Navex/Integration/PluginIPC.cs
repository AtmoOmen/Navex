using System.Numerics;
using Dalamud.Plugin;
using Navex.Core.Navigation.Enums;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;
using Navex.Movement.Execution;
using Navex.Navigation;

namespace Navex.Integration;

internal sealed class PluginIPC
(
    IDalamudPluginInterface pluginInterface,
    ActiveNavmeshState      navmeshState,
    NavmeshLoadPipeline     loadPipeline,
    PathfindingCoordinator  pathfinding,
    PathPlanStore           planStore,
    MovementPlanExecutor    movementExecutor,
    AsyncMoveRequest        move,
    GameWorldState          worldState
)
    : IPluginLifecycle
{
    private const string IPC_PREFIX = "Navex.";

    private readonly List<Action> unregisterActions = [];

    public void Start()
    {
        RegisterFunc("Mesh.IsReady",       () => navmeshState.IsReady);
        RegisterFunc("Mesh.BuildProgress", () => loadPipeline.LoadTaskProgress);
        RegisterFunc("Mesh.Reload",        () => loadPipeline.Reload(true));
        RegisterFunc("Mesh.Rebuild",       () => loadPipeline.Reload(false));

        RegisterFunc
        (
            "Query.Mesh.NearestPoint",
            (Vector3 p, Vector3 halfExtents, bool allowUnreachable) =>
                navmeshState.Planner?.FindNearestPointOnMesh(p, halfExtents, allowUnreachable)
        );
        RegisterFunc
        (
            "Query.Mesh.Contains",
            (Vector3 p, Vector3 halfExtents, bool allowUnreachable) =>
                navmeshState.Planner?.ContainsPointOnMesh(p, halfExtents, allowUnreachable) == true
        );
        RegisterFunc
        (
            "Query.Mesh.IsReachable",
            (Vector3 from, Vector3 to) =>
                navmeshState.Planner?.IsReachableOnMesh(from, to) == true
        );
        RegisterFunc
        (
            "Query.Mesh.FloorPoint",
            (Vector3 p, float halfExtentXZ, bool allowUnreachable) =>
                navmeshState.Planner?.FindReachablePointOnFloor(worldState.ReferencePosition, p, halfExtentXZ, allowUnreachable)
        );

        RegisterFunc
        (
            "Query.Volume.NearestPoint",
            (Vector3 p, Vector3 halfExtents, bool allowUnreachable) =>
                navmeshState.Planner?.FindNearestPointInVolume(worldState.ReferencePosition, p, halfExtents, allowUnreachable)
        );
        RegisterFunc
        (
            "Query.Volume.Contains",
            (Vector3 p, Vector3 halfExtents, bool allowUnreachable) =>
                navmeshState.Planner?.ContainsPointInVolume(worldState.ReferencePosition, p, halfExtents, allowUnreachable) == true
        );
        RegisterFunc
        (
            "Query.Volume.IsReachable",
            (Vector3 from, Vector3 to) =>
                navmeshState.Planner?.IsReachableInVolume(from, to) == true
        );
        RegisterFunc
        (
            "Query.FlagPoint",
            navmeshState.FindFlagPoint
        );

        RegisterFunc
        (
            "Plan.Path",
            (Vector3 from, Vector3 to, bool fly, float tolerance, CancellationToken cancel) =>
                PlanPathAsync(from, to, fly, tolerance, cancel)
        );
        RegisterAction<ulong>("Plan.Release", planStore.Release);
        RegisterAction("Plan.CancelAll", pathfinding.CancelAll);

        RegisterFunc("Move.To",      (Vector3 dest, bool  fly, float tolerance) => move.MoveTo(dest, fly, tolerance));
        RegisterFunc("Move.ToFlag",  (bool    fly,  float tolerance) => move.MoveToFlag(fly, tolerance));
        RegisterFunc("Move.Execute", (ulong   planID) => move.Execute(planID));
        RegisterAction("Move.Stop", move.Stop);
        RegisterFunc("Move.IsBusy",   () => move.IsBusy);
        RegisterFunc("Move.GetState", () => (int)move.GetState());
        RegisterAction<bool>("Move.SetPaused", paused => movementExecutor.MovementAllowed = !paused);
        RegisterFunc("Move.GetWaypoints", () => movementExecutor.Waypoints);
    }

    public void Stop()
    {
        foreach (var action in unregisterActions)
            action();

        unregisterActions.Clear();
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
        if (navmeshState.Planner == null)
            return ((int)PathfindStatus.Failed, 0UL, []);

        var path = await pathfinding.QueryPathDetailedAsync(from, to, fly, MathF.Max(0, tolerance), externalCancel: cancel);
        var planID = path.Succeeded ?
                         planStore.Store(path) :
                         0UL;
        return ((int)path.Status, planID, path.Waypoints);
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
