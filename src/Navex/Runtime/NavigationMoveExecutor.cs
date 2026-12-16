using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Core.Plan;
using Navex.Core.Query;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;

namespace Navex.Runtime;

public sealed class NavigationMoveExecutor
(
    PluginConfigStore   configStore,
    NavDataStore        dataStore,
    NavigationService   navigationService,
    NavigationPlanStore planStore,
    IGroundSpatialQuery groundQuery,
    GameWorldState      worldState,
    GameControlService  gameControl,
    CameraAlignmentHook camera,
    MovementInputHook   movement,
    ICondition          condition,
    IPluginLog          log
) : IDisposable
{
    private const float DEFAULT_STEP_TOLERANCE = 0.25f;

    private const float STUCK_MIN_MOVEMENT_SQ = 0.25f * 0.25f;

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    private NavigationPath? activePath;

    private int activeStepIndex;

    private Task<NavigationPath>? pendingPlanTask;

    private CancellationTokenSource? pendingCancelSource;

    private bool pendingPreferFlight;

    private Vector3 lastProgressPosition;

    private DateTime lastProgressTimestamp;

    private DateTime nextJumpAllowedAt;

    public bool MovementAllowed { get; set; } = true;

    public bool IsRunning =>
        activePath != null;

    public bool IsBusy =>
        activePath      != null ||
        pendingPlanTask != null;

    public List<Vector3> Waypoints =>
        CollectRemainingWaypoints();

    private bool IsAirborne =>
        condition[ConditionFlag.InFlight] ||
        condition[ConditionFlag.Diving];

    public void Dispose()
    {
        Stop();
        ResetHooks();
    }

    public NavigationMoveState GetState()
    {
        if (!IsBusy)
        {
            return NavigationMoveState.Idle;
        }

        if (!MovementAllowed)
        {
            return NavigationMoveState.Paused;
        }

        return pendingPlanTask != null ?
                   NavigationMoveState.Planning :
                   NavigationMoveState.Moving;
    }

    public bool MoveTo
    (
        Vector3 destination,
        bool    preferFlight,
        float   tolerance = 0f
    )
    {
        var resolvedTolerance = tolerance > 0f ?
                                    tolerance :
                                    configStore.Current.PathTolerance;

        CancelPendingPlan();
        pendingPreferFlight = preferFlight;
        pendingCancelSource = new();

        var start     = worldState.ReferencePosition;
        var current   = dataStore.Current;
        var hasFlight = current?.Flight != null;
        var dist      = Vector3.Distance(start, destination);
        log.Debug
        (
            $"[NavigationMoveExecutor] 开始算路: Start={start:f2}, Target={destination:f2}, Dist={dist:f1}, PreferFlight={preferFlight}, HasFlight={hasFlight}, Tol={resolvedTolerance:f2}"
        );

        var request = new HybridQueryRequest
        (
            start,
            destination,
            preferFlight,
            resolvedTolerance
        );

        pendingPlanTask = navigationService.PlanHybridAsync(request, pendingCancelSource.Token);
        return true;
    }

    public bool MoveToFlag
    (
        bool  preferFlight,
        float tolerance = 0f
    )
    {
        if (!worldState.TryGetFlagMarker(out var playerPosition, out var flagMarker))
        {
            return false;
        }

        Vector3 target;

        if (dataStore.Current?.Ground is { } ground &&
            groundQuery.FindPointOnFloor(ground, flagMarker, MathF.Max(5f, tolerance)) is { } floorPt)
        {
            target = floorPt;
        }
        else
        {
            target = new(flagMarker.X, playerPosition.Y, flagMarker.Z);
            log.Warning($"[NavigationMoveExecutor] 旗帜位置未命中地面网格，使用当前高度回退: {target:f2}");
        }

        return MoveTo(target, preferFlight, tolerance);
    }

    public bool ExecutePlan
    (
        ulong planID
    )
    {
        if (!planStore.TryConsume(planID, out var path) ||
            path is not { Succeeded: true })
        {
            return false;
        }

        CancelPendingPlan();
        BeginPath(path);
        return true;
    }

    public void ExecutePath
    (
        NavigationPath path
    )
    {
        if (!path.Succeeded)
        {
            return;
        }

        CancelPendingPlan();
        BeginPath(path);
    }

    public void Stop()
    {
        CancelPendingPlan();
        activePath      = null;
        activeStepIndex = 0;
        ResetHooks();
    }

    public void Update()
    {
        PollPendingPlan();

        var player = worldState.LocalPlayer;

        if (player     == null ||
            activePath == null)
        {
            ResetHooks();
            return;
        }

        if (configStore.Current.CancelMoveOnUserInput &&
            movement.UserInput)
        {
            Stop();
            return;
        }

        if (!MovementAllowed)
        {
            ResetHooks();
            return;
        }

        var playerPos = player.Position;
        AdvanceCompletedSteps(playerPos);

        if (activePath      == null ||
            activeStepIndex >= activePath.Steps.Count)
        {
            Stop();
            return;
        }

        var step = activePath.Steps[activeStepIndex];
        DriveStep(step, playerPos);
        CheckStuckAndRepath(playerPos);
    }

    private void PollPendingPlan()
    {
        if (pendingPlanTask is not { IsCompleted: true } completedTask)
        {
            return;
        }

        var cancelSource = pendingCancelSource;
        pendingPlanTask     = null;
        pendingCancelSource = null;

        try
        {
            if (completedTask.IsCompletedSuccessfully)
            {
                var result = completedTask.Result;

                if (result.Succeeded)
                {
                    log.Debug
                    (
                        $"[NavigationMoveExecutor] 算路完成: Mode={result.RequestedMode}, Status={result.Status}, Steps={result.Steps.Count}, Target={result.FinalDestination:f2}"
                    );
                    BeginPath(result);
                }
                else
                {
                    log.Warning
                    (
                        $"[NavigationMoveExecutor] 算路未找到路径: Mode={result.RequestedMode}, Status={result.Status}, Target={result.RequestedDestination:f2}"
                    );
                }
            }
            else if (completedTask.IsFaulted)
            {
                log.Warning($"[NavigationMoveExecutor] 算路任务失败: {completedTask.Exception?.GetBaseException().Message}");
            }
        }
        finally
        {
            cancelSource?.Dispose();
        }
    }

    private void BeginPath
    (
        NavigationPath path
    )
    {
        activePath            = path;
        activeStepIndex       = 0;
        lastProgressPosition  = worldState.ReferencePosition;
        lastProgressTimestamp = DateTime.UtcNow;
    }

    private void AdvanceCompletedSteps
    (
        Vector3 playerPos
    )
    {
        while (activePath      != null &&
               activeStepIndex < activePath.Steps.Count)
        {
            var step        = activePath.Steps[activeStepIndex];
            var isFinalStep = activeStepIndex == activePath.Steps.Count - 1;

            if (!IsStepReached(step, playerPos, isFinalStep))
            {
                break;
            }

            activeStepIndex++;
            lastProgressPosition  = playerPos;
            lastProgressTimestamp = DateTime.UtcNow;
        }
    }

    private bool IsStepReached
    (
        NavigationStep step,
        Vector3        playerPos,
        bool           isFinalStep
    )
    {
        var tolerance = MathF.Max(DEFAULT_STEP_TOLERANCE, step.Tolerance);

        return step.Action switch
        {
            NavigationActionKind.Fly     => IsFlightStepReached(step, playerPos, tolerance, isFinalStep),
            NavigationActionKind.Takeoff => IsTakeoffStepReached(step, playerPos, tolerance),
            NavigationActionKind.Land    => IsLandStepReached(step, playerPos, isFinalStep),
            _                            => IsHorizontalReached(playerPos, step.End, tolerance)
        };
    }

    private static bool IsFlightStepReached
    (
        NavigationStep step,
        Vector3        playerPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        var reachRadius = isFinalStep ?
                              MathF.Max(0.5f,  tolerance) :
                              MathF.Max(0.65f, tolerance);
        var distSq = Vector3.DistanceSquared(playerPos, step.End);

        if (distSq <= reachRadius * reachRadius)
        {
            return true;
        }

        if (isFinalStep ||
            distSq > 1f)
        {
            return false;
        }

        var segDir = step.End - step.Start;
        return segDir.LengthSquared()                    > 0.01f &&
               Vector3.Dot(playerPos - step.End, segDir) >= 0f;
    }

    private bool IsTakeoffStepReached
    (
        NavigationStep step,
        Vector3        playerPos,
        float          tolerance
    )
    {
        if (!IsAirborne)
        {
            return false;
        }

        return Vector3.Distance(playerPos, step.End) <= MathF.Max(1.0f, tolerance) ||
               playerPos.Y                           >= step.End.Y - 0.5f;
    }

    private bool IsLandStepReached
    (
        NavigationStep step,
        Vector3        playerPos,
        bool           isFinalStep
    )
    {
        if (!IsAirborne)
        {
            return true;
        }

        return isFinalStep                                &&
               step.Tolerance                        > 0f &&
               Vector3.Distance(playerPos, step.End) <= step.Tolerance;
    }

    private static bool IsHorizontalReached
    (
        Vector3 current,
        Vector3 target,
        float   tolerance
    )
    {
        var dx = target.X - current.X;
        var dz = target.Z - current.Z;
        var dy = MathF.Abs(target.Y - current.Y);
        return (dx * dx) + (dz * dz) <= tolerance * tolerance &&
               dy                    <= 1.2f;
    }

    private void DriveStep
    (
        NavigationStep step,
        Vector3        playerPos
    )
    {
        var now = DateTime.UtcNow;

        if (step.Action == NavigationActionKind.Takeoff &&
            !IsAirborne)
        {
            movement.Enabled = false;
            camera.Enabled   = false;

            if (now >= nextJumpAllowedAt &&
                gameControl.CanJump())
            {
                gameControl.ExecuteJump();
                nextJumpAllowedAt = now.AddSeconds(JUMP_COOLDOWN_SECONDS);
            }

            gameControl.ResetAFKTime();
            return;
        }

        var verticalControl = step.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff or NavigationActionKind.Land;
        var target          = step.End;

        if (step.Action == NavigationActionKind.Land &&
            IsAirborne)
        {
            var dx = target.X - playerPos.X;
            var dz = target.Z - playerPos.Z;

            if ((dx * dx) + (dz * dz) <= 1f)
            {
                target.Y -= 1.5f;
            }
        }

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = verticalControl;
        movement.Precision            = 0.05f;

        if (configStore.Current.AlignCameraToMovement)
        {
            var delta = target - playerPos;
            camera.Enabled        = true;
            camera.DesiredAzimuth = Angle.FromDirectionXZ(delta) + 180.Degrees();
            camera.DesiredAltitude = verticalControl ?
                                         -Angle.FromDirection(new(delta.Y, new Vector2(delta.X, delta.Z).Length())) :
                                         default;
        }
        else
        {
            camera.Enabled = false;
        }

        if (step.Action == NavigationActionKind.Jump &&
            now         >= nextJumpAllowedAt         &&
            ShouldTriggerJump(step, playerPos)       &&
            gameControl.CanJump())
        {
            gameControl.ExecuteJump();
            nextJumpAllowedAt = now.AddSeconds(JUMP_COOLDOWN_SECONDS);
        }

        gameControl.ResetAFKTime();
    }

    private static bool ShouldTriggerJump
    (
        NavigationStep step,
        Vector3        playerPos
    )
    {
        if (playerPos.Y >= step.End.Y - 0.25f)
        {
            return false;
        }

        var dx = step.Start.X - playerPos.X;
        var dz = step.Start.Z - playerPos.Z;
        return (dx * dx) + (dz * dz) <= 1.5f * 1.5f;
    }

    private void CheckStuckAndRepath
    (
        Vector3 playerPos
    )
    {
        if (!configStore.Current.HandlePlayerStuck)
        {
            return;
        }

        if (Vector3.DistanceSquared(playerPos, lastProgressPosition) >= STUCK_MIN_MOVEMENT_SQ)
        {
            lastProgressPosition  = playerPos;
            lastProgressTimestamp = DateTime.UtcNow;
            return;
        }

        var stuckSeconds = MathF.Max(0.5f, configStore.Current.UnstuckDetectionSeconds);

        if ((DateTime.UtcNow - lastProgressTimestamp).TotalSeconds < stuckSeconds ||
            pendingPlanTask                                        != null        ||
            activePath                                             == null)
        {
            return;
        }

        var target = activePath.RequestedDestination;
        var tol    = activePath.DestinationTolerance;
        var fly    = pendingPreferFlight;

        log.Warning($"[NavigationMoveExecutor] 检测到位移停滞，触发避让重算，目标 = {target:f2}");
        lastProgressTimestamp = DateTime.UtcNow;

        var request = new HybridQueryRequest
        (
            playerPos,
            target,
            fly,
            tol,
            new AvoidanceConstraint(playerPos, 1.5f)
        );

        pendingCancelSource = new();
        pendingPlanTask     = navigationService.PlanHybridAsync(request, pendingCancelSource.Token);
    }

    private List<Vector3> CollectRemainingWaypoints()
    {
        if (activePath      == null ||
            activeStepIndex >= activePath.Steps.Count)
        {
            return [];
        }

        var result = new List<Vector3>(activePath.Steps.Count - activeStepIndex);

        for (var i = activeStepIndex; i < activePath.Steps.Count; ++i)
        {
            result.Add(activePath.Steps[i].End);
        }

        return result;
    }

    private void CancelPendingPlan()
    {
        var cts = pendingCancelSource;
        pendingCancelSource = null;
        pendingPlanTask     = null;
        cts?.Cancel();
        cts?.Dispose();
    }

    private void ResetHooks()
    {
        movement.Enabled = false;
        camera.Enabled   = false;
    }
}
