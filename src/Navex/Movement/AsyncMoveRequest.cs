using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Navigation.Enums;
using Navex.Core.Navigation.Models;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement.Execution;
using Navex.Movement.Planning;
using Navex.Navigation;

namespace Navex.Movement;

public sealed class AsyncMoveRequest : IDisposable
{
    private const float DUPLICATE_REQUEST_DISTANCE_SQ = 0.000001f;

    private readonly PluginConfigStore        configStore;
    private readonly ActiveNavmeshState       navmeshState;
    private readonly PathfindingCoordinator   pathfinding;
    private readonly MovementPlanExecutor     executor;
    private readonly PathPlanStore            planStore;
    private readonly MovementPlanBuilder      planBuilder;
    private readonly GameWorldState           worldState;
    private readonly DalamudNavigationLogger  navigationLogger;
    private readonly IPluginLog               log;
    private          Task<PostprocessedPath>? pendingTask;
    private          CancellationTokenSource? pendingTaskCancelSource;
    private          PendingMoveRequest?      pendingMoveRequest;
    private          ExternalMoveRequest?     activeExternalMoveRequest;
    private          RecoveryRetry?           recoveryRetry;

    public bool TaskInProgress => pendingTask != null;

    public bool IsBusy =>
        pendingTask   != null ||
        recoveryRetry != null ||
        executor.IsRunning;

    internal AsyncMoveRequest
    (
        PluginConfigStore       configStore,
        ActiveNavmeshState      navmeshState,
        PathfindingCoordinator  pathfinding,
        MovementPlanExecutor    executor,
        PathPlanStore           planStore,
        MovementPlanBuilder     planBuilder,
        GameWorldState          worldState,
        DalamudNavigationLogger navigationLogger,
        IPluginLog              log
    )
    {
        this.configStore      = configStore;
        this.navmeshState     = navmeshState;
        this.pathfinding      = pathfinding;
        this.executor         = executor;
        this.planStore        = planStore;
        this.planBuilder      = planBuilder;
        this.worldState       = worldState;
        this.navigationLogger = navigationLogger;
        this.log              = log;

        this.executor.OnMovementFailure += OnMovementFailure;
    }

    public void Dispose()
    {
        executor.OnMovementFailure -= OnMovementFailure;
        pendingTaskCancelSource?.Cancel();

        if (pendingTask != null)
        {
            if (!pendingTask.IsCompleted)
                pendingTask.Wait();
            pendingTask.Dispose();
            pendingTask = null;
        }

        pendingTaskCancelSource?.Dispose();
        pendingTaskCancelSource = null;
    }

    public void Update()
    {
        if (pendingTask   == null &&
            recoveryRetry == null &&
            !executor.IsRunning)
            activeExternalMoveRequest = null;

        if (recoveryRetry is { } scheduled &&
            pendingTask  == null           &&
            DateTime.Now >= scheduled.ExecuteAt)
        {
            recoveryRetry = null;
            executor.Stop();
            log.Information($"[自动防卡] 随机位移完成，重新算路：目标 = {scheduled.Destination:f3}");
            MoveToInternal(scheduled.Destination, scheduled.Fly, scheduled.Range, PathRequestOrigin.RepathAfterUnstuck);
        }

        if (pendingTask is { IsCompleted: true })
        {
            log.Information("算路任务已完成");

            try
            {
                var result  = pendingTask.Result;
                var request = pendingMoveRequest;

                if (result.Succeeded)
                {
                    executor.Execute(planBuilder.Build(result));
                    activeExternalMoveRequest =
                        request is { Origin: PathRequestOrigin.Normal or PathRequestOrigin.RepathAfterConditionChange } ?
                            new(result.RequestedDestination, request.Value.Fly, request.Value.Range) :
                            null;
                    recoveryRetry = null;
                }
                else if (request is { Origin: PathRequestOrigin.RepathAfterUnstuck })
                {
                    HandleFailedRepathAfterUnstuck(request.Value);
                }
                else
                {
                    activeExternalMoveRequest = null;
                }
            }
            catch (OperationCanceledException)
            {
                activeExternalMoveRequest = null;
            }
            catch (Exception ex)
            {
                activeExternalMoveRequest = null;
                navigationLogger.LogAndChatError(ex, "算路失败");
            }

            pendingTask.Dispose();
            pendingTask = null;
            pendingTaskCancelSource?.Dispose();
            pendingTaskCancelSource = null;
            pendingMoveRequest      = null;
        }
    }

    public NavigationMoveState GetState()
    {
        if (!IsBusy)
            return NavigationMoveState.Idle;

        if (!executor.MovementAllowed)
            return NavigationMoveState.Paused;

        if (executor.IsUnstucking ||
            recoveryRetry != null)
            return NavigationMoveState.Unstucking;

        return pendingTask != null ?
                   NavigationMoveState.Planning :
                   NavigationMoveState.Moving;
    }

    public bool Execute
    (
        ulong planID
    )
    {
        if (!planStore.TryConsume(planID, out var path) ||
            !path.Succeeded)
            return false;

        recoveryRetry = null;
        CancelPendingPathfind();
        executor.Execute(planBuilder.Build(path));
        activeExternalMoveRequest = new(path.RequestedDestination, path.RequestedMode == NavigationMode.Flight, path.DestinationTolerance);
        return true;
    }

    public bool MoveTo
    (
        Vector3 dest,
        bool    fly,
        float   range = 0
    ) =>
        MoveToInternal(dest, fly, range, PathRequestOrigin.Normal);

    public bool MoveToFlag
    (
        bool  fly,
        float range = 0
    )
    {
        if (navmeshState.Planner == null ||
            !worldState.TryGetFlagMarker(out var from, out var flagMarker))
            return false;

        var resolvedDestinationTolerance = range > 0 ?
                                               range :
                                               configStore.Current.PathTolerance;

        if (IsDuplicateExternalRequest(new(flagMarker, fly, resolvedDestinationTolerance)))
        {
            log.Debug($"忽略重复 {(fly ? "飞行" : "地面")} 旗标移动请求：坐标 = ({flagMarker.X:f1}, {flagMarker.Z:f1})");
            return true;
        }

        if (pendingTask != null)
            CancelPendingPathfind();

        recoveryRetry = null;
        var toleranceStr = resolvedDestinationTolerance > 0 ?
                               $"，终点容差 = {resolvedDestinationTolerance:f3}" :
                               string.Empty;
        log.Info($"已排队 {(fly ? "飞行" : "地面")} 旗标移动：坐标 = ({flagMarker.X:f1}, {flagMarker.Z:f1}){toleranceStr}");
        pendingTaskCancelSource = new();
        pendingTask             = pathfinding.QueryFlagPathDetailedAsync(from, flagMarker, fly, resolvedDestinationTolerance, pendingTaskCancelSource.Token);
        pendingMoveRequest      = new(flagMarker, fly, resolvedDestinationTolerance, PathRequestOrigin.Normal);
        return true;
    }

    public void Stop()
    {
        recoveryRetry             = null;
        pendingMoveRequest        = null;
        activeExternalMoveRequest = null;
        executor.Stop();
        CancelPendingPathfind();
    }

    private void OnMovementFailure
    (
        MovementFailureContext failure
    )
    {
        switch (failure.Reason)
        {
            case MovementFailureReason.RepathRequiredAfterUnstuck:
                log.Information($"[自动防卡] 随机位移结束，开始重新算路：目标 = {failure.RequestedDestination:f3}");
                MoveToInternal
                (
                    failure.RequestedDestination,
                    failure.RequestedMode == NavigationMode.Flight,
                    failure.DestinationTolerance,
                    PathRequestOrigin.RepathAfterUnstuck
                );
                break;
            case MovementFailureReason.RepathRequired:
                log.Information($"[自动算路] 检测到 ConditionFlag.Unknown101 消失，开始重新算路：目标 = {failure.RequestedDestination:f3}");
                MoveToInternal
                (
                    failure.RequestedDestination,
                    failure.RequestedMode == NavigationMode.Flight,
                    failure.DestinationTolerance,
                    PathRequestOrigin.RepathAfterConditionChange
                );
                break;
        }
    }

    private void CancelPendingPathfind()
    {
        var previousCancelSource = pendingTaskCancelSource;
        var previousTask         = pendingTask;

        pendingTaskCancelSource = null;
        pendingTask             = null;
        pendingMoveRequest      = null;

        previousCancelSource?.Cancel();

        if (previousTask is { IsCompleted: true })
            previousTask.Dispose();

        previousCancelSource?.Dispose();
    }

    private bool MoveToInternal
    (
        Vector3           dest,
        bool              fly,
        float             range,
        PathRequestOrigin origin
    )
    {
        var resolvedDestinationTolerance = range > 0 ?
                                               range :
                                               configStore.Current.PathTolerance;
        var externalRequest = new ExternalMoveRequest(dest, fly, resolvedDestinationTolerance);

        if (origin == PathRequestOrigin.Normal &&
            IsDuplicateExternalRequest(externalRequest))
        {
            log.Debug($"忽略重复 {(fly ? "飞行" : "地面")} 移动请求：目标 = {dest:f3}");
            return true;
        }

        if (pendingTask != null)
            CancelPendingPathfind();

        recoveryRetry = null;
        var toleranceStr = resolvedDestinationTolerance > 0 ?
                               $"，终点容差 = {resolvedDestinationTolerance:f3}" :
                               string.Empty;
        log.Info($"已排队 {(fly ? "飞行" : "地面")} 移动：目标 = {dest:f3}{toleranceStr}");
        pendingTaskCancelSource = new();
        pendingTask = pathfinding.QueryPathDetailedAsync
            (worldState.ReferencePosition, dest, fly, resolvedDestinationTolerance, externalCancel: pendingTaskCancelSource.Token);
        pendingMoveRequest = new(dest, fly, resolvedDestinationTolerance, origin);
        return true;
    }

    private bool IsDuplicateExternalRequest
    (
        ExternalMoveRequest request
    ) =>
        IsEquivalentExternalRequest(pendingMoveRequest,        request) ||
        IsEquivalentExternalRequest(activeExternalMoveRequest, request);

    private static bool IsEquivalentExternalRequest
    (
        PendingMoveRequest? existing,
        ExternalMoveRequest request
    )
    {
        if (existing is not { } current)
            return false;

        return current.Origin is PathRequestOrigin.Normal or PathRequestOrigin.RepathAfterConditionChange &&
               IsEquivalentExternalRequest(new ExternalMoveRequest(current.Destination, current.Fly, current.Range), request);
    }

    private static bool IsEquivalentExternalRequest
    (
        ExternalMoveRequest? existing,
        ExternalMoveRequest  request
    )
    {
        if (existing is not { } current)
            return false;

        return current.Fly                                                       == request.Fly   &&
               MathF.Abs(current.Range - request.Range)                          <= float.Epsilon &&
               Vector3.DistanceSquared(current.Destination, request.Destination) <= DUPLICATE_REQUEST_DISTANCE_SQ;
    }

    private void HandleFailedRepathAfterUnstuck
    (
        PendingMoveRequest request
    )
    {
        if (worldState.LocalPlayer is not { } player)
        {
            log.Warning("[自动防卡] 重新算路失败，且当前不存在本地玩家，无法继续执行随机位移");
            return;
        }

        if (navmeshState.Planner is not { } planner)
        {
            log.Warning("[自动防卡] 重新算路失败，且导航查询不可用，无法继续执行随机位移");
            return;
        }

        if (!MovementUnstuckController.TryResolveRecoveryTarget(planner, player.Position, request.Fly, out var recoveryTarget))
        {
            log.Warning("[自动防卡] 重新算路失败，且未找到新的随机位移目标点");
            return;
        }

        log.Warning($"[自动防卡] 新位置算路失败，继续随机位移 1 秒后再次重算：临时目标 = {recoveryTarget:f3}");
        executor.Move([recoveryTarget], !request.Fly, goalPosition: request.Destination, tolerance: request.Range);
        recoveryRetry = new(request.Destination, request.Fly, request.Range, DateTime.Now.AddSeconds(1));
    }

    private enum PathRequestOrigin
    {
        Normal,
        RepathAfterUnstuck,
        RepathAfterConditionChange
    }

    private readonly record struct ExternalMoveRequest
    (
        Vector3 Destination,
        bool    Fly,
        float   Range
    );

    private readonly record struct PendingMoveRequest
    (
        Vector3           Destination,
        bool              Fly,
        float             Range,
        PathRequestOrigin Origin
    );

    private readonly record struct RecoveryRetry
    (
        Vector3  Destination,
        bool     Fly,
        float    Range,
        DateTime ExecuteAt
    );
}
