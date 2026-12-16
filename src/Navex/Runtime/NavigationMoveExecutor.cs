using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Core.Navigation.Enums;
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
    private const float MIN_FINAL_TOLERANCE = 0.05f;

    private const float INTERMEDIATE_GROUND_TOLERANCE = 0.25f;

    private const float INTERMEDIATE_FLIGHT_TOLERANCE = 0.65f;

    private const float STUCK_MIN_MOVEMENT_SQ = 0.25f * 0.25f;

    private const float STUCK_MIN_PROGRESS = 0.2f;

    private const int MAX_STUCK_RETRIES = 3;

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    private const float TAKEOFF_COOLDOWN_SECONDS = 0.35f;

    private const int MAX_TAKEOFF_FAILURES = 3;

    private const float RECOVERY_CLIMB_HEIGHT = 2.5f;

    private const float TAKEOFF_MIN_AIR_CLEARANCE = 0.35f;

    private const float LAND_APPROACH_ALTITUDE = 1.5f;

    private const float LAND_DESCEND_OFFSET = 1.5f;

    private const float LAND_GROUND_WALK_MAX_DIST_SQ = 6f * 6f;

    private const float LAND_GROUND_WALK_MAX_DY = 2.5f;

    private const float CAMERA_MIN_HORIZ_DIST_SQ = 0.5f * 0.5f;

    private NavigationPath? activePath;

    private int activeStepIndex;

    private Task<NavigationPath>? pendingPlanTask;

    private CancellationTokenSource? pendingCancelSource;

    private Vector3? previousPosition;

    private Vector3 lastProgressPosition;

    private long lastProgressTimestamp;

    private float? bestStepDistanceSq;

    private int stuckRetryCount;

    private long nextJumpAllowedTimestamp;

    private long nextTakeoffAllowedTimestamp;

    private int takeoffFailCount;

    private float? takeoffGroundY;

    private float? recoveryClimbTargetY;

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
        condition[ConditionFlag.Diving]   ||
        gameControl.GetMovementState() is 1 or 2;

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
        if (preferFlight &&
            !gameControl.IsFlightZoneAllowed())
        {
            log.Warning($"[NavigationMoveExecutor] 当前区域不允许飞行，拒绝飞行寻路请求: Status={GameControlService.GetFlightAllowedStatus()}");
            return false;
        }

        var resolvedTolerance = tolerance > 0f ?
                                    tolerance :
                                    configStore.Current.PathTolerance;

        CancelPendingPlan();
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
        activePath           = null;
        activeStepIndex      = 0;
        previousPosition     = null;
        takeoffGroundY       = null;
        recoveryClimbTargetY = null;
        takeoffFailCount     = 0;
        stuckRetryCount      = 0;
        bestStepDistanceSq   = null;
        ResetHooks();
    }

    public void Update()
    {
        PollPendingPlan();

        if (activePath == null)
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

        var currentPos = worldState.ReferencePosition;

        if (!MovementAllowed ||
            IsExecutionGated())
        {
            ResetHooks();
            ResetStuckClock(currentPos);
            previousPosition = currentPos;
            return;
        }

        var prevPos = previousPosition ?? currentPos;
        previousPosition = currentPos;

        AdvanceCompletedSteps(currentPos, prevPos);

        if (activePath      == null ||
            activeStepIndex >= activePath.Steps.Count)
        {
            Stop();
            return;
        }

        var step = activePath.Steps[activeStepIndex];

        if (step.Action == NavigationActionKind.Land &&
            !IsAirborne                              &&
            !CanWalkToLandTarget(step, currentPos))
        {
            TriggerRepath(currentPos, "降落阶段提前触地且偏离目标过远", false);
            return;
        }

        var pauseStuckTimer = DriveStep(step, currentPos);

        if (pauseStuckTimer ||
            !movement.NativeInputAllowed)
        {
            ResetStuckClock(currentPos);
            return;
        }

        CheckStuckAndRepath(step, currentPos);
    }

    private bool IsExecutionGated() =>
        !worldState.IsTerritoryFullyLoaded      ||
        worldState.IsInCutscene                 ||
        condition[ConditionFlag.BetweenAreas]   ||
        condition[ConditionFlag.BetweenAreas51] ||
        condition[ConditionFlag.Unconscious]    ||
        worldState.LocalPlayer is { IsDead: true };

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
        gameControl.CancelAutoControl();

        var startPos = worldState.ReferencePosition;
        activePath           = path;
        activeStepIndex      = 0;
        previousPosition     = startPos;
        takeoffGroundY       = null;
        recoveryClimbTargetY = null;
        takeoffFailCount     = 0;
        bestStepDistanceSq   = null;
        ResetStuckClock(startPos);
    }

    private void AdvanceCompletedSteps
    (
        Vector3 currentPos,
        Vector3 prevPos
    )
    {
        while (activePath      != null &&
               activeStepIndex < activePath.Steps.Count)
        {
            var step        = activePath.Steps[activeStepIndex];
            var isFinalStep = activeStepIndex == activePath.Steps.Count - 1;

            if (!IsStepReached(step, currentPos, prevPos, isFinalStep))
            {
                break;
            }

            activeStepIndex++;
            takeoffGroundY       = null;
            recoveryClimbTargetY = null;
            takeoffFailCount     = 0;
            stuckRetryCount      = 0;
            bestStepDistanceSq   = null;
            ResetStuckClock(currentPos);
        }
    }

    private bool IsStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        bool           isFinalStep
    )
    {
        var tolerance = ResolveStepTolerance(step, isFinalStep);

        return step.Action switch
        {
            NavigationActionKind.Fly        => IsFlightStepReached(step, currentPos, prevPos, tolerance, isFinalStep),
            NavigationActionKind.Takeoff    => IsTakeoffStepReached(step, currentPos, tolerance),
            NavigationActionKind.Land       => IsLandStepReached(step, currentPos, prevPos, tolerance, isFinalStep),
            NavigationActionKind.Teleport   => IsTransferStepReached(step, currentPos, tolerance),
            NavigationActionKind.ClientPath => IsTransferStepReached(step, currentPos, tolerance),
            _                               => IsGroundStepReached(step, currentPos, prevPos, tolerance, isFinalStep)
        };
    }

    private static float ResolveStepTolerance
    (
        NavigationStep step,
        bool           isFinalStep
    )
    {
        if (isFinalStep)
        {
            return MathF.Max(MIN_FINAL_TOLERANCE, step.Tolerance);
        }

        var intermediateDefault = step.Action == NavigationActionKind.Fly ?
                                      INTERMEDIATE_FLIGHT_TOLERANCE :
                                      INTERMEDIATE_GROUND_TOLERANCE;
        return MathF.Max(intermediateDefault, step.Tolerance);
    }

    private bool IsFlightStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (!IsAirborne &&
            !isFinalStep)
        {
            return false;
        }

        var distSq = Vector3.DistanceSquared(currentPos, step.End);

        if (distSq <= tolerance * tolerance)
        {
            return true;
        }

        var sweepCaptureRadius = isFinalStep ?
                                     MathF.Max(tolerance, 0.2f) :
                                     tolerance;

        if (WaypointProgressionMath.DistanceToLineSegment(step.End, prevPos, currentPos) <= sweepCaptureRadius)
        {
            return true;
        }

        if (isFinalStep)
        {
            return false;
        }

        var segDir = step.End - step.Start;
        return segDir.LengthSquared()                                                          > 0.01f &&
               Vector3.Dot(currentPos - step.End, segDir)                                      >= 0f   &&
               WaypointProgressionMath.DistanceToLineSegment(currentPos, step.Start, step.End) <= 2.5f;
    }

    private bool IsTakeoffStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        float          tolerance
    )
    {
        if (!IsAirborne)
        {
            return false;
        }

        var radius = MathF.Max(1.0f, tolerance);

        if (Vector3.DistanceSquared(currentPos, step.End) <= radius * radius)
        {
            return true;
        }

        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        return currentPos.Y >= step.End.Y - 0.5f &&
               (dx * dx)                  + (dz * dz) <= 1.5f * 1.5f;
    }

    private bool IsLandStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (!IsAirborne)
        {
            var landTol = MathF.Max(tolerance, 0.35f);
            return IsHorizontalReached(currentPos, prevPos, step.End, landTol, 1.5f);
        }

        return isFinalStep                                        &&
               step.Tolerance                                > 0f &&
               Vector3.DistanceSquared(currentPos, step.End) <= step.Tolerance * step.Tolerance;
    }

    private static bool IsTransferStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        float          tolerance
    )
    {
        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        var dy = MathF.Abs(step.End.Y - currentPos.Y);
        var r  = MathF.Max(1.0f, tolerance);
        return (dx * dx) + (dz * dz) <= r * r &&
               dy                    <= 2.0f;
    }

    private static bool IsGroundStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (IsHorizontalReached(currentPos, prevPos, step.End, tolerance, 1.2f))
        {
            return true;
        }

        if (isFinalStep)
        {
            return false;
        }

        var dy = MathF.Abs(step.End.Y - currentPos.Y);

        if (dy > 1.5f)
        {
            return false;
        }

        var flatStart = step.Start with { Y = 0f };
        var flatEnd   = step.End with { Y = 0f };
        var flatCurr  = currentPos with { Y = 0f };
        var segDir    = flatEnd - flatStart;

        return segDir.LengthSquared()                                                      > 0.01f &&
               Vector3.Dot(flatCurr - flatEnd, segDir)                                     >= 0f   &&
               WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= 1.2f;
    }

    private static bool IsHorizontalReached
    (
        Vector3 current,
        Vector3 previous,
        Vector3 target,
        float   tolerance,
        float   maxDy
    )
    {
        var dy = MathF.Abs(target.Y - current.Y);

        if (dy > maxDy)
        {
            return false;
        }

        var dx = target.X - current.X;
        var dz = target.Z - current.Z;

        if ((dx * dx) + (dz * dz) <= tolerance * tolerance)
        {
            return true;
        }

        var flatTarget = target with { Y = 0f };
        var flatPrev   = previous with { Y = 0f };
        var flatCurr   = current with { Y = 0f };
        var capture    = MathF.Max(tolerance, 0.1f);
        return WaypointProgressionMath.DistanceToLineSegment(flatTarget, flatPrev, flatCurr) <= capture;
    }

    private static bool CanWalkToLandTarget
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        var dy = MathF.Abs(step.End.Y - currentPos.Y);
        return (dx * dx) + (dz * dz) <= LAND_GROUND_WALK_MAX_DIST_SQ &&
               dy                    <= LAND_GROUND_WALK_MAX_DY;
    }

    private bool DriveStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        gameControl.CancelAutoControl();

        return step.Action switch
        {
            NavigationActionKind.Takeoff or NavigationActionKind.Fly when !IsAirborne => DriveTakeoff(step, currentPos),
            NavigationActionKind.Teleport or NavigationActionKind.ClientPath          => DriveTransferStep(step, currentPos),
            _                                                                         => DriveMovementStep(step, currentPos)
        };
    }

    private bool DriveMovementStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var verticalControl = step.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff ||
                              (step.Action == NavigationActionKind.Land &&
                               IsAirborne);

        var target = ResolveDriveTarget(step, currentPos);

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = verticalControl;
        movement.Precision            = MIN_FINAL_TOLERANCE;

        UpdateCameraAlignment(currentPos, target, verticalControl);

        if (step.Action == NavigationActionKind.Jump)
        {
            TryExecuteStepJump(step, currentPos);
        }

        gameControl.ResetAFKTime();
        return false;
    }

    private bool DriveTakeoff
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        ResetHooks();

        var status = GameControlService.GetFlightAllowedStatus();

        if (status == Control.FlightAllowedStatus.NotMounted)
        {
            takeoffGroundY = null;
            gameControl.ResetAFKTime();
            return true;
        }

        if (status != Control.FlightAllowedStatus.CanFly)
        {
            log.Warning($"[NavigationMoveExecutor] 当前状态无法起飞，中止飞行路径: Status={status}");
            Stop();
            return true;
        }

        var now           = Stopwatch.GetTimestamp();
        var movementState = gameControl.GetMovementState();
        var isSwimming    = movementState == 3;
        var isMidAirJump  = gameControl.IsMidAirJump();

        if (!isSwimming &&
            !isMidAirJump)
        {
            takeoffGroundY = currentPos.Y;

            if (!gameControl.IsJumping()        &&
                now >= nextJumpAllowedTimestamp &&
                gameControl.CanJump())
            {
                gameControl.ExecuteJump();
                nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
            }

            gameControl.ResetAFKTime();
            return false;
        }

        var groundY = takeoffGroundY ?? currentPos.Y;
        var hasClearedAir = isSwimming ||
                            currentPos.Y >= groundY + TAKEOFF_MIN_AIR_CLEARANCE;

        if (hasClearedAir &&
            now >= nextTakeoffAllowedTimestamp)
        {
            nextTakeoffAllowedTimestamp = now + (long)(TAKEOFF_COOLDOWN_SECONDS * Stopwatch.Frequency);

            if (gameControl.TryStartFlight())
            {
                takeoffFailCount = 0;
                takeoffGroundY   = null;

                if (step.Action == NavigationActionKind.Fly)
                {
                    recoveryClimbTargetY = currentPos.Y + RECOVERY_CLIMB_HEIGHT;
                }
            }
            else
            {
                takeoffFailCount++;

                if (takeoffFailCount >= MAX_TAKEOFF_FAILURES)
                {
                    takeoffFailCount = 0;
                    takeoffGroundY   = null;
                    TriggerRepath(currentPos, "连续底层起飞失败", true);
                }
            }
        }

        gameControl.ResetAFKTime();
        return false;
    }

    private bool DriveTransferStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (!movement.NativeInputAllowed)
        {
            ResetHooks();
            gameControl.ResetAFKTime();
            return true;
        }

        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;
        var target = (dxStart * dxStart) + (dzStart * dzStart) > 0.75f * 0.75f ?
                         step.Start :
                         step.End;

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = false;
        movement.Precision            = MIN_FINAL_TOLERANCE;

        UpdateCameraAlignment(currentPos, target, false);
        gameControl.ResetAFKTime();
        return false;
    }

    private Vector3 ResolveDriveTarget
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (step.Action == NavigationActionKind.Fly &&
            recoveryClimbTargetY is { } climbY)
        {
            if (currentPos.Y >= climbY - 0.35f)
            {
                recoveryClimbTargetY = null;
            }
            else
            {
                return currentPos with { Y = climbY };
            }
        }

        var target = step.End;

        if (step.Action == NavigationActionKind.Land &&
            IsAirborne)
        {
            var dx = target.X - currentPos.X;
            var dz = target.Z - currentPos.Z;

            if ((dx * dx) + (dz * dz) > 1f)
            {
                target.Y = MathF.Max(currentPos.Y, target.Y + LAND_APPROACH_ALTITUDE);
            }
            else
            {
                target.Y -= LAND_DESCEND_OFFSET;
            }
        }

        return target;
    }

    private void UpdateCameraAlignment
    (
        Vector3 currentPos,
        Vector3 target,
        bool    verticalControl
    )
    {
        if (!configStore.Current.AlignCameraToMovement)
        {
            camera.Enabled = false;
            return;
        }

        var delta   = target              - currentPos;
        var horizSq = (delta.X * delta.X) + (delta.Z * delta.Z);
        camera.Enabled       = true;
        camera.AlignAltitude = verticalControl;

        if (horizSq >= CAMERA_MIN_HORIZ_DIST_SQ)
        {
            camera.DesiredAzimuth = Angle.FromDirectionXZ(delta) + 180.Degrees();
        }

        if (verticalControl)
        {
            camera.DesiredAltitude = -Angle.FromDirection(new(delta.Y, MathF.Sqrt(horizSq)));
        }
    }

    private void TryExecuteStepJump
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (IsAirborne ||
            gameControl.IsJumping())
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();

        if (now < nextJumpAllowedTimestamp       ||
            !ShouldTriggerJump(step, currentPos) ||
            !gameControl.CanJump())
        {
            return;
        }

        gameControl.ExecuteJump();
        nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
    }

    private static bool ShouldTriggerJump
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;

        if ((dxStart * dxStart) + (dzStart * dzStart) > 1.0f * 1.0f)
        {
            return false;
        }

        if (step.End.Y > step.Start.Y + 0.25f)
        {
            return currentPos.Y < step.End.Y - 0.25f;
        }

        var dxEnd = step.End.X - currentPos.X;
        var dzEnd = step.End.Z - currentPos.Z;
        return (dxEnd * dxEnd) + (dzEnd * dzEnd) > 0.75f * 0.75f;
    }

    private void CheckStuckAndRepath
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (!configStore.Current.HandlePlayerStuck ||
            activePath      == null                ||
            pendingPlanTask != null)
        {
            return;
        }

        var stepDistSq = Vector3.DistanceSquared(currentPos, step.End);
        var improvedGoal = bestStepDistanceSq is not { } bestDistSq ||
                           MathF.Sqrt(bestDistSq) - MathF.Sqrt(stepDistSq) >= STUCK_MIN_PROGRESS;

        if (improvedGoal)
        {
            bestStepDistanceSq = stepDistSq;
            ResetStuckClock(currentPos);
            return;
        }

        if (Vector3.DistanceSquared(currentPos, lastProgressPosition) >= STUCK_MIN_MOVEMENT_SQ &&
            stepDistSq                                                < bestStepDistanceSq)
        {
            bestStepDistanceSq = stepDistSq;
            ResetStuckClock(currentPos);
            return;
        }

        var stuckSeconds = MathF.Max(0.5f, configStore.Current.UnstuckDetectionSeconds);
        var elapsedSec   = Stopwatch.GetElapsedTime(lastProgressTimestamp).TotalSeconds;

        if (elapsedSec < stuckSeconds)
        {
            return;
        }

        stuckRetryCount++;

        if (stuckRetryCount > MAX_STUCK_RETRIES)
        {
            log.Warning($"[NavigationMoveExecutor] 连续卡死重算已达上限 ({MAX_STUCK_RETRIES} 次)，停止导航");
            Stop();
            return;
        }

        TriggerRepath(currentPos, $"检测到位移停滞 ({stuckRetryCount}/{MAX_STUCK_RETRIES})", true);
    }

    private void TriggerRepath
    (
        Vector3 currentPos,
        string  reason,
        bool    withAvoidance
    )
    {
        if (activePath      == null ||
            pendingPlanTask != null)
        {
            return;
        }

        var target = activePath.RequestedDestination;
        var tol    = activePath.DestinationTolerance;
        var fly    = activePath.RequestedMode == NavigationMode.Flight;

        if (fly &&
            !gameControl.IsFlightZoneAllowed())
        {
            log.Warning($"[NavigationMoveExecutor] {reason}，且当前区域不允许飞行，停止导航");
            Stop();
            return;
        }

        log.Warning($"[NavigationMoveExecutor] {reason}，触发重算，目标 = {target:f2}");
        ResetStuckClock(currentPos);

        var avoidanceRadius = 1.5f + ((stuckRetryCount - 1) * 0.75f);
        AvoidanceConstraint? avoidance = withAvoidance ?
                                             new(currentPos, MathF.Max(1.5f, avoidanceRadius)) :
                                             null;

        var request = new HybridQueryRequest
        (
            currentPos,
            target,
            fly,
            tol,
            avoidance
        );

        pendingCancelSource = new();
        pendingPlanTask     = navigationService.PlanHybridAsync(request, pendingCancelSource.Token);
    }

    private void ResetStuckClock
    (
        Vector3 position
    )
    {
        lastProgressPosition  = position;
        lastProgressTimestamp = Stopwatch.GetTimestamp();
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
