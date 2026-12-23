using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Core.Data;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;
using Navex.Core.Query;
using Navex.Core.World;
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
    GameWorldState      worldState,
    GameControlService  gameControl,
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

    private const float STUCK_RECOVERY_DISTANCE_SQ = 2.0f * 2.0f;

    private const int MAX_STUCK_RETRIES = 3;

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    private const float JUMP_LAND_MAX_DY_BELOW = 0.35f;

    private const float JUMP_RUN_UP_TIMEOUT_SECONDS = 1.2f;

    private const float JUMP_RUN_UP_STALL_SECONDS = 0.35f;

    private const int MAX_JUMP_RUN_UP_ATTEMPTS = 2;

    private const float JUMP_ALIGNMENT_MAX_RAD = 35f * (MathF.PI / 180f);

    private const int MAX_JUMP_FAILURES = 1;

    private const float TAKEOFF_COOLDOWN_SECONDS = 0.35f;

    private const int MAX_TAKEOFF_FAILURES = 3;

    private const float RECOVERY_CLIMB_HEIGHT = 2.5f;

    private const float LAND_APPROACH_ALTITUDE = 1.5f;

    private const float LAND_DESCEND_OFFSET = 1.5f;

    private const float LAND_GROUND_WALK_MAX_DIST_SQ = 6f * 6f;

    private const float LAND_GROUND_WALK_MAX_DY = 2.5f;

    private const float DIVE_TRANSITION_COOLDOWN_SECONDS = 0.5f;

    private const float DIVE_ENTRY_TRIGGER_RADIUS_SQ = 2.0f * 2.0f;

    private const float DIVE_EXIT_TRIGGER_RADIUS_SQ = 2.5f * 2.5f;

    private enum JumpExecutionPhase
    {
        None,
        PrepareRunUp,
        RunAndLaunch,
        Airborne
    }

    private NavigationPath? activePath;

    private ulong currentPlanID;

    private long pendingPlanEpoch;

    private bool pendingIsRepath;

    private bool isPaused;

    private int activeStepIndex;

    private Task<NavigationPath>? pendingPlanTask;

    private CancellationTokenSource? pendingRepathCancelSource;

    private Vector3? previousPosition;

    private Vector3 lastProgressPosition;

    private long lastProgressTimestamp;

    private float? bestStepDistanceSq;

    private Vector3? stuckOriginPosition;

    private int stuckRetryCount;

    private long nextJumpAllowedTimestamp;

    private long nextTakeoffAllowedTimestamp;

    private long nextDiveTransitionTimestamp;

    private int takeoffFailCount;

    private float? takeoffGroundY;

    private float? recoveryClimbTargetY;

    private JumpExecutionPhase jumpPhase;

    private Vector3 jumpRunUpAnchorPos;

    private long jumpPhaseTimestamp;

    private long jumpRunUpProgressTimestamp;

    private int jumpRunUpAttempts;

    private int jumpFailCount;

    private bool jumpAllowCloseLaunch;

    private long observedSessionEpoch;

    public bool MovementAllowed
    {
        get => !isPaused;
        set => SetPaused(!value);
    }

    public ulong CurrentPlanID =>
        dataStore.SessionEpoch == observedSessionEpoch ?
            currentPlanID :
            0UL;

    public bool IsRunning =>
        dataStore.SessionEpoch == observedSessionEpoch &&
        activePath             != null;

    public bool IsBusy =>
        dataStore.SessionEpoch == observedSessionEpoch &&
        (activePath      != null ||
         pendingPlanTask != null);

    public List<Vector3> Waypoints =>
        CollectRemainingWaypoints();

    public NavigationPath? GetActivePath() =>
        activePath;

    public int GetActiveStepIndex() =>
        activeStepIndex;

    public NavigationMoveDiagnostics GetDiagnostics()
    {
        var path       = activePath;
        var totalSteps = path?.Steps.Count ?? 0;
        var stepIdx = path != null ?
                          Math.Clamp(activeStepIndex, 0, totalSteps) :
                          0;
        var remaining = Math.Max(0, totalSteps - stepIdx);
        NavigationActionKind? currentAction = path    != null &&
                                              stepIdx < totalSteps ?
                                                  path.Steps[stepIdx].Action :
                                                  null;
        var stuckElapsed = path                  != null &&
                           lastProgressTimestamp > 0 ?
                               Stopwatch.GetElapsedTime(lastProgressTimestamp).TotalSeconds :
                               0d;

        return new
        (
            GetState(),
            MovementAllowed,
            stepIdx,
            totalSteps,
            remaining,
            currentAction,
            jumpPhase.ToString(),
            stuckRetryCount,
            takeoffFailCount,
            jumpFailCount,
            stuckElapsed,
            configStore.Current.UnstuckDetectionSeconds
        );
    }

    public void Dispose()
    {
        Stop();
        ResetHooks();
    }

    public NavigationMoveState GetState()
    {
        if (!IsBusy)
            return NavigationMoveState.Idle;

        if (isPaused)
            return NavigationMoveState.Paused;

        return pendingPlanTask != null ?
                   NavigationMoveState.Planning :
                   NavigationMoveState.Moving;
    }

    public void SetPaused
    (
        bool paused
    )
    {
        if (!IsBusy)
        {
            isPaused = false;
            return;
        }

        if (isPaused == paused)
            return;

        isPaused = paused;

        if (currentPlanID != 0UL &&
            activePath    != null)
        {
            planStore.UpdateExecution
            (
                currentPlanID,
                activeStepIndex,
                isPaused ?
                    NavigationPlanState.Paused :
                    NavigationPlanState.Moving
            );
        }
    }

    public ulong MoveTo
    (
        Vector3        destination,
        NavigationMode mode      = NavigationMode.Hybrid,
        float          tolerance = 0f
    )
    {
        var start   = worldState.ReferencePosition;
        var current = dataStore.Current;

        if (!CanPlanMove(current, mode, destination, null))
            return 0UL;

        var resolvedTolerance = tolerance > 0f ?
                                    tolerance :
                                    configStore.Current.PathTolerance;

        return StartManagedMovePlan
        (
            destination,
            cancel => navigationService.PlanAsync(start, destination, mode, resolvedTolerance, null, cancel),
            $"[NavigationMoveExecutor] 开始算路: Start={start:f2}, Target={destination:f2}, Dist={Vector3.Distance(start, destination):f1}, Mode={mode}, HasFlight={current!.Flight != null}, Diving={gameControl.IsDiving()}, Tol={resolvedTolerance:f2}"
        );
    }

    public bool ExecutePlan
    (
        ulong planID
    )
    {
        if (!planStore.TryBeginExecution(planID, out var path) ||
            path is not { Succeeded: true })
            return false;

        StopInternal(NavigationPlanState.Canceled);
        observedSessionEpoch = dataStore.SessionEpoch;
        currentPlanID        = planID;
        isPaused             = false;
        BeginPath(path);
        return true;
    }

    public void ExecutePath
    (
        NavigationPath path
    )
    {
        if (!path.Succeeded)
            return;

        StopInternal(NavigationPlanState.Canceled);
        observedSessionEpoch = dataStore.SessionEpoch;
        isPaused             = false;
        BeginPath(path);
    }

    public void Stop() =>
        StopInternal(NavigationPlanState.Canceled);

    public void Update()
    {
        if (dataStore.SessionEpoch != observedSessionEpoch)
        {
            StopInternal(NavigationPlanState.Invalid);
            return;
        }

        PollPendingPlan();

        if (activePath == null)
        {
            ResetHooks();
            return;
        }

        if (configStore.Current.CancelMoveOnUserInput &&
            movement.UserInput)
        {
            StopInternal(NavigationPlanState.UserCanceled);
            return;
        }

        var currentPos = worldState.ReferencePosition;

        if (isPaused ||
            IsExecutionGated())
        {
            ResetHooks();
            ResetStuckClock(currentPos);
            previousPosition = currentPos;
            return;
        }

        var prevPos = previousPosition ?? currentPos;
        previousPosition = currentPos;

        var completedTransfer = AdvanceCompletedSteps(currentPos, prevPos);

        if (activePath      == null ||
            activeStepIndex >= activePath.Steps.Count)
        {
            StopInternal(NavigationPlanState.Arrived);
            return;
        }

        var step = activePath.Steps[activeStepIndex];

        if (completedTransfer &&
            HasPostTransferDomainMismatch(step))
        {
            ResetHooks();
            TriggerTransitionRepath(currentPos, "传送后移动域变化，衔接后续路径");
            return;
        }

        if (step.Action == NavigationActionKind.Land &&
            !gameControl.IsFlying()                  &&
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

    private ulong StartManagedMovePlan
    (
        Vector3                                       destination,
        Func<CancellationToken, Task<NavigationPath>> startPlan,
        string                                        logMessage
    )
    {
        StopInternal(NavigationPlanState.Canceled);
        observedSessionEpoch = dataStore.SessionEpoch;
        isPaused             = false;
        pendingIsRepath      = false;

        var cancelSource = new CancellationTokenSource();
        var planID       = planStore.CreatePending(cancelSource, destination, out var epoch);
        currentPlanID    = planID;
        pendingPlanEpoch = epoch;
        log.Debug(logMessage);

        try
        {
            pendingPlanTask = startPlan(cancelSource.Token);
        }
        catch (Exception ex)
        {
            log.Warning($"[NavigationMoveExecutor] 启动算路失败: {ex.Message}");
            planStore.FailPlanning(planID, epoch);
            currentPlanID    = 0UL;
            pendingPlanEpoch = 0L;
            return 0UL;
        }

        return planID;
    }

    private void StopInternal
    (
        NavigationPlanState terminalState
    )
    {
        var previousPlanID = currentPlanID;
        observedSessionEpoch = dataStore.SessionEpoch;
        CancelPendingRepath();
        pendingPlanTask      = null;
        pendingIsRepath      = false;
        pendingPlanEpoch     = 0L;
        currentPlanID        = 0UL;
        activePath           = null;
        activeStepIndex      = 0;
        isPaused             = false;
        previousPosition     = null;
        takeoffGroundY       = null;
        recoveryClimbTargetY = null;
        takeoffFailCount     = 0;
        stuckRetryCount      = 0;
        stuckOriginPosition  = null;
        bestStepDistanceSq   = null;
        ResetJumpState();
        ResetHooks();

        if (previousPlanID != 0UL &&
            terminalState  != NavigationPlanState.Invalid)
            planStore.CompleteExecution(previousPlanID, terminalState);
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
            return;

        var isRepath = pendingIsRepath;
        var cancelSource = isRepath ?
                               pendingRepathCancelSource :
                               null;
        var planID    = currentPlanID;
        var planEpoch = pendingPlanEpoch;

        pendingPlanTask = null;
        pendingIsRepath = false;

        if (isRepath)
            pendingRepathCancelSource = null;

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

                    if (isRepath)
                    {
                        if (planID != 0UL)
                            planStore.ReplaceActivePath(planID, result);

                        BeginPath(result);
                    }
                    else if (planID == 0UL ||
                             planStore.TryBeginDirectExecution(planID, planEpoch, result))
                    {
                        stuckRetryCount     = 0;
                        stuckOriginPosition = null;
                        BeginPath(result);
                    }
                    else
                        currentPlanID = 0UL;
                }
                else
                {
                    log.Warning
                    (
                        $"[NavigationMoveExecutor] 算路未找到路径: Mode={result.RequestedMode}, Status={result.Status}, Target={result.RequestedDestination:f2}"
                    );

                    if (!isRepath &&
                        planID != 0UL)
                    {
                        planStore.CompletePlanning(planID, planEpoch, result);
                        currentPlanID = 0UL;
                    }
                }
            }
            else if (completedTask.IsFaulted)
            {
                log.Warning($"[NavigationMoveExecutor] 算路任务失败: {completedTask.Exception?.GetBaseException().Message}");

                if (!isRepath &&
                    planID != 0UL)
                {
                    planStore.FailPlanning(planID, planEpoch);
                    currentPlanID = 0UL;
                }
            }
            else if (!isRepath &&
                     planID != 0UL)
                currentPlanID = 0UL;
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
        ResetJumpState();
        ResetStuckClock(startPos);
    }

    private bool AdvanceCompletedSteps
    (
        Vector3 currentPos,
        Vector3 prevPos
    )
    {
        var previousStepIndex = activeStepIndex;
        var completedTransfer = false;

        while (activePath      != null &&
               activeStepIndex < activePath.Steps.Count)
        {
            var step        = activePath.Steps[activeStepIndex];
            var isFinalStep = activeStepIndex == activePath.Steps.Count - 1;

            if (!IsStepReached(step, currentPos, prevPos, isFinalStep))
                break;

            var isTransfer = step.Action is NavigationActionKind.Teleport or NavigationActionKind.ClientPath;
            completedTransfer |= isTransfer;

            activeStepIndex++;
            takeoffGroundY       = null;
            recoveryClimbTargetY = null;
            takeoffFailCount     = 0;
            bestStepDistanceSq   = null;

            if (isTransfer                                                                     ||
                step.Action is NavigationActionKind.EnterDive or NavigationActionKind.ExitDive ||
                HasRecoveredFromStuck(currentPos))
            {
                stuckRetryCount     = 0;
                stuckOriginPosition = null;
            }

            ResetJumpState();
            ResetStuckClock(currentPos);
        }

        if (activeStepIndex != previousStepIndex &&
            currentPlanID   != 0UL)
        {
            planStore.UpdateExecution
            (
                currentPlanID,
                activeStepIndex,
                isPaused ?
                    NavigationPlanState.Paused :
                    NavigationPlanState.Moving
            );
        }

        return completedTransfer;
    }

    private bool HasPostTransferDomainMismatch
    (
        NavigationStep nextStep
    ) =>
        gameControl.IsDiving() ?
            nextStep.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff or NavigationActionKind.Land or NavigationActionKind.Walk
                or NavigationActionKind.Jump :
            nextStep.Action is NavigationActionKind.DiveMove or NavigationActionKind.ExitDive;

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
            NavigationActionKind.DiveMove   => IsDiveMoveStepReached(step, currentPos, prevPos, tolerance, isFinalStep),
            NavigationActionKind.EnterDive  => gameControl.IsDiving(),
            NavigationActionKind.ExitDive   => !gameControl.IsDiving(),
            NavigationActionKind.Jump       => IsJumpStepReached(step, currentPos, prevPos, tolerance, isFinalStep),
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
            return MathF.Max(MIN_FINAL_TOLERANCE, step.Tolerance);

        var intermediateDefault = step.Action is NavigationActionKind.Fly or NavigationActionKind.DiveMove ?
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
        if (!gameControl.IsFlying() &&
            !isFinalStep)
            return false;

        return Is3DStepReached(step, currentPos, prevPos, tolerance, isFinalStep);
    }

    private bool IsDiveMoveStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (!gameControl.IsDiving() &&
            !isFinalStep)
            return false;

        return Is3DStepReached(step, currentPos, prevPos, tolerance, isFinalStep);
    }

    private static bool Is3DStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        var distSq = Vector3.DistanceSquared(currentPos, step.End);

        if (distSq <= tolerance * tolerance)
            return true;

        var sweepCaptureRadius = isFinalStep ?
                                     MathF.Max(tolerance, 0.2f) :
                                     tolerance;

        if (WaypointProgressionMath.DistanceToLineSegment(step.End, prevPos, currentPos) <= sweepCaptureRadius)
            return true;

        if (isFinalStep)
            return false;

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
        if (!gameControl.IsFlying())
            return false;

        var radius = MathF.Max(1.0f, tolerance);

        if (Vector3.DistanceSquared(currentPos, step.End) <= radius * radius)
            return true;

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
        if (!gameControl.IsFlying())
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
        var r  = MathF.Max(3.0f, tolerance);

        if ((dx * dx) + (dz * dz) > r * r ||
            dy                    > 4.5f)
            return false;

        return Vector3.DistanceSquared(currentPos, step.Start) >= Vector3.DistanceSquared(currentPos, step.End) ||
               Vector3.DistanceSquared(step.Start, step.End)   <= 4f * 4f;
    }

    private bool IsJumpStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (gameControl.IsFlying() ||
            gameControl.IsDiving() ||
            gameControl.IsJumping())
            return false;

        if (currentPos.Y < step.End.Y - JUMP_LAND_MAX_DY_BELOW)
            return false;

        var landTolerance = MathF.Max(tolerance, 0.35f);

        if (IsHorizontalReached(currentPos, prevPos, step.End, landTolerance, 1.0f))
            return true;

        if (isFinalStep)
            return false;

        var flatStart = step.Start with
        {
            Y = 0f
        };
        var flatEnd = step.End with
        {
            Y = 0f
        };
        var flatCurr = currentPos with
        {
            Y = 0f
        };
        var segDir = flatEnd - flatStart;

        return segDir.LengthSquared()                                                      > 0.01f &&
               Vector3.Dot(flatCurr - flatEnd, segDir)                                     >= 0f   &&
               WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= 1.2f;
    }

    private bool IsGroundStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        float          tolerance,
        bool           isFinalStep
    )
    {
        if (isFinalStep &&
            gameControl.IsFlying())
            return false;

        if (IsHorizontalReached(currentPos, prevPos, step.End, tolerance, 1.2f))
            return true;

        if (isFinalStep)
            return false;

        var dy = MathF.Abs(step.End.Y - currentPos.Y);

        if (dy > 1.5f)
            return false;

        var flatStart = step.Start with
        {
            Y = 0f
        };
        var flatEnd = step.End with
        {
            Y = 0f
        };
        var flatCurr = currentPos with
        {
            Y = 0f
        };
        var segDir = flatEnd - flatStart;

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
            return false;

        var dx = target.X - current.X;
        var dz = target.Z - current.Z;

        if ((dx * dx) + (dz * dz) <= tolerance * tolerance)
            return true;

        var flatTarget = target with
        {
            Y = 0f
        };
        var flatPrev = previous with
        {
            Y = 0f
        };
        var flatCurr = current with
        {
            Y = 0f
        };
        var capture = MathF.Max(tolerance, 0.1f);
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
            NavigationActionKind.Takeoff or NavigationActionKind.Fly when !gameControl.IsFlying() => DriveTakeoff(step, currentPos),
            NavigationActionKind.DiveMove when !gameControl.IsDiving()                            => DriveUnexpectedDiveState(currentPos),
            NavigationActionKind.EnterDive                                                        => DriveEnterDive(step, currentPos),
            NavigationActionKind.ExitDive                                                         => DriveExitDive(step, currentPos),
            NavigationActionKind.Jump when !gameControl.IsFlying()                                => DriveJumpStep(step, currentPos),
            NavigationActionKind.Teleport or NavigationActionKind.ClientPath                      => DriveTransferStep(step, currentPos),
            _                                                                                     => DriveMovementStep(step, currentPos)
        };
    }

    private bool DriveUnexpectedDiveState
    (
        Vector3 currentPos
    )
    {
        ResetHooks();
        TriggerRepath(currentPos, "水下移动阶段已脱离潜水状态", false);
        return true;
    }

    private bool DriveMovementStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var isFlyingGroundStep = gameControl.IsFlying() &&
                                 step.Action is NavigationActionKind.Walk or NavigationActionKind.Drop or NavigationActionKind.Jump or NavigationActionKind.Land;

        if (isFlyingGroundStep &&
            step.Action == NavigationActionKind.Jump)
            ResetJumpState();

        var verticalControl = step.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff or NavigationActionKind.DiveMove ||
                              isFlyingGroundStep;

        var target = ResolveDriveTarget(step, currentPos);

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = verticalControl;
        movement.Precision            = MIN_FINAL_TOLERANCE;

        gameControl.ResetAFKTime();
        return false;
    }

    private bool DriveEnterDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (gameControl.IsDiving())
        {
            ResetHooks();
            return false;
        }

        var entryPoint = step.Start;
        var dx         = entryPoint.X - currentPos.X;
        var dz         = entryPoint.Z - currentPos.Z;
        var horizSq    = (dx * dx)    + (dz * dz);
        var isFlying   = gameControl.IsFlying();

        if (horizSq > DIVE_ENTRY_TRIGGER_RADIUS_SQ ||
            (isFlying && currentPos.Y > entryPoint.Y + 1.5f))
        {
            var approach = isFlying ?
                               entryPoint with
                               {
                                   Y = entryPoint.Y + 0.5f
                               } :
                               entryPoint;
            movement.Enabled              = true;
            movement.DesiredPosition      = approach;
            movement.AllowVerticalControl = isFlying;
            movement.Precision            = MIN_FINAL_TOLERANCE;
            gameControl.ResetAFKTime();
            return false;
        }

        var now = Stopwatch.GetTimestamp();

        if (now >= nextDiveTransitionTimestamp)
        {
            nextDiveTransitionTimestamp = now + (long)(DIVE_TRANSITION_COOLDOWN_SECONDS * Stopwatch.Frequency);
            gameControl.TryStartDive();
        }

        if (isFlying)
        {
            movement.Enabled = true;
            movement.DesiredPosition = entryPoint with
            {
                Y = entryPoint.Y - 1.5f
            };
            movement.AllowVerticalControl = true;
            movement.Precision            = MIN_FINAL_TOLERANCE;
        }
        else
            ResetHooks();

        gameControl.ResetAFKTime();
        return false;
    }

    private bool DriveExitDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (!gameControl.IsDiving())
        {
            ResetHooks();
            return false;
        }

        var exitAnchor = step.Start;
        var dx         = exitAnchor.X - currentPos.X;
        var dz         = exitAnchor.Z - currentPos.Z;
        var horizSq    = (dx * dx)    + (dz * dz);

        if (horizSq <= DIVE_EXIT_TRIGGER_RADIUS_SQ)
        {
            var now = Stopwatch.GetTimestamp();

            if (now >= nextDiveTransitionTimestamp)
            {
                nextDiveTransitionTimestamp = now + (long)(DIVE_TRANSITION_COOLDOWN_SECONDS * Stopwatch.Frequency);
                gameControl.TrySurface();
            }
        }

        var climbTarget = horizSq > DIVE_EXIT_TRIGGER_RADIUS_SQ ?
                              exitAnchor :
                              step.End with
                              {
                                  Y = step.End.Y + 2.0f
                              };

        movement.Enabled              = true;
        movement.DesiredPosition      = climbTarget;
        movement.AllowVerticalControl = true;
        movement.Precision            = MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return false;
    }

    private bool DriveJumpStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (!gameControl.IsFlying() &&
            !gameControl.IsDiving() &&
            gameControl.IsJumping())
        {
            jumpPhase = JumpExecutionPhase.Airborne;
            DriveGroundTo(step.End);
            return false;
        }

        if (jumpPhase == JumpExecutionPhase.Airborne)
        {
            jumpPhase = JumpExecutionPhase.None;

            if (currentPos.Y < step.End.Y - JUMP_LAND_MAX_DY_BELOW)
            {
                jumpFailCount++;
                jumpRunUpAttempts    = 0;
                jumpAllowCloseLaunch = false;

                if (jumpFailCount > MAX_JUMP_FAILURES)
                {
                    ResetJumpState();
                    TriggerRepath(currentPos, "跳跃未能到达目标高度", true);
                    return false;
                }
            }
        }

        var deltaY  = step.End.Y - currentPos.Y;
        var toEndXZ = new Vector3(step.End.X - currentPos.X, 0f, step.End.Z - currentPos.Z);
        var distXZ  = toEndXZ.Length();

        if (deltaY <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
        {
            DriveGroundTo(step.End);
            TryExecuteFlatJump(step, currentPos);
            return false;
        }

        var targetSpeed  = gameControl.GetTargetMoveSpeed();
        var currentSpeed = gameControl.GetCurrentMoveSpeed();
        var effectiveSpeed = currentSpeed > 0.5f ?
                                 MathF.Max(currentSpeed, targetSpeed * 0.85f) :
                                 targetSpeed;

        if (!WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow(deltaY, effectiveSpeed, out var minDist, out var maxDist))
        {
            ResetJumpState();
            TriggerRepath(currentPos, "跳跃目标高度超出物理极限", true);
            return false;
        }

        var linkDirXZ = new Vector3(step.End.X - step.Start.X, 0f, step.End.Z - step.Start.Z);

        if (linkDirXZ.LengthSquared() < 0.01f)
            linkDirXZ = toEndXZ;

        if (linkDirXZ.LengthSquared() < 1e-4f)
        {
            DriveGroundTo(step.End);
            return false;
        }

        linkDirXZ = Vector3.Normalize(linkDirXZ);
        var idealDist     = Math.Clamp(minDist     + 0.30f, minDist,                                                  MathF.Max(minDist, maxDist - 0.15f));
        var runUpBackDist = Math.Clamp(idealDist   + 0.50f, minDist                                          + 0.35f, maxDist);
        var runUpTarget   = new Vector3(step.End.X - (linkDirXZ.X * runUpBackDist), currentPos.Y, step.End.Z - (linkDirXZ.Z * runUpBackDist));
        var now           = Stopwatch.GetTimestamp();

        if (jumpPhase == JumpExecutionPhase.PrepareRunUp)
        {
            var movedX = currentPos.X - jumpRunUpAnchorPos.X;
            var movedZ = currentPos.Z - jumpRunUpAnchorPos.Z;

            if ((movedX * movedX) + (movedZ * movedZ) >= 0.10f * 0.10f)
            {
                jumpRunUpAnchorPos         = currentPos;
                jumpRunUpProgressTimestamp = now;
            }

            var runUpElapsed = Stopwatch.GetElapsedTime(jumpPhaseTimestamp,         now).TotalSeconds;
            var stallElapsed = Stopwatch.GetElapsedTime(jumpRunUpProgressTimestamp, now).TotalSeconds;

            if (distXZ       >= idealDist                   ||
                runUpElapsed >= JUMP_RUN_UP_TIMEOUT_SECONDS ||
                stallElapsed >= JUMP_RUN_UP_STALL_SECONDS)
            {
                if (distXZ < minDist)
                    jumpAllowCloseLaunch = true;

                jumpPhase = JumpExecutionPhase.RunAndLaunch;
            }
            else
            {
                DriveGroundTo(runUpTarget);
                return false;
            }
        }
        else if (!jumpAllowCloseLaunch &&
                 distXZ < minDist)
        {
            if (jumpRunUpAttempts < MAX_JUMP_RUN_UP_ATTEMPTS)
            {
                jumpRunUpAttempts++;
                jumpPhase                  = JumpExecutionPhase.PrepareRunUp;
                jumpPhaseTimestamp         = now;
                jumpRunUpAnchorPos         = currentPos;
                jumpRunUpProgressTimestamp = now;
                DriveGroundTo(runUpTarget);
                return false;
            }

            jumpAllowCloseLaunch = true;
        }

        jumpPhase = JumpExecutionPhase.RunAndLaunch;
        DriveGroundTo(step.End);

        var canLaunchDistance = jumpAllowCloseLaunch ?
                                    distXZ <= maxDist :
                                    distXZ >= minDist &&
                                    distXZ <= maxDist;
        var canLaunchSpeed = jumpAllowCloseLaunch ||
                             currentSpeed >= targetSpeed * 0.65f;

        if (canLaunchDistance               &&
            canLaunchSpeed                  &&
            IsAlignedWithDirection(toEndXZ) &&
            now >= nextJumpAllowedTimestamp &&
            gameControl.CanJump())
        {
            gameControl.ExecuteJump();
            nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
            jumpPhase                = JumpExecutionPhase.Airborne;
            jumpAllowCloseLaunch     = false;
        }

        return false;
    }

    private void DriveGroundTo
    (
        Vector3 target
    )
    {
        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = false;
        movement.Precision            = MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
    }

    private bool IsAlignedWithDirection
    (
        Vector3 directionXZ
    )
    {
        var player = worldState.LocalPlayer;

        if (player                      == null ||
            directionXZ.LengthSquared() < 1e-4f)
            return true;

        var desired = Angle.FromDirectionXZ(directionXZ);
        var delta   = (desired - player.Rotation.Radians()).Normalized().Rad;
        return MathF.Abs(delta) <= JUMP_ALIGNMENT_MAX_RAD;
    }

    private void TryExecuteFlatJump
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (gameControl.IsFlying() ||
            gameControl.IsDiving() ||
            gameControl.IsJumping())
            return;

        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;

        if ((dxStart * dxStart) + (dzStart * dzStart) > 1.0f * 1.0f)
            return;

        var dxEnd = step.End.X - currentPos.X;
        var dzEnd = step.End.Z - currentPos.Z;

        if ((dxEnd * dxEnd) + (dzEnd * dzEnd) <= 0.75f * 0.75f)
            return;

        var now = Stopwatch.GetTimestamp();

        if (now < nextJumpAllowedTimestamp ||
            !gameControl.CanJump())
            return;

        gameControl.ExecuteJump();
        nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
        jumpPhase                = JumpExecutionPhase.Airborne;
    }

    private void ResetJumpState()
    {
        jumpPhase                  = JumpExecutionPhase.None;
        jumpRunUpAnchorPos         = default;
        jumpPhaseTimestamp         = 0;
        jumpRunUpProgressTimestamp = 0;
        jumpRunUpAttempts          = 0;
        jumpFailCount              = 0;
        jumpAllowCloseLaunch       = false;
    }

    private bool DriveTakeoff
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        ResetHooks();

        if (gameControl.IsDiving())
        {
            TriggerRepath(currentPos, "飞行或起飞阶段处于潜水状态", false);
            return true;
        }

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

        var now          = Stopwatch.GetTimestamp();
        var isSwimming   = gameControl.IsSwimming();
        var isMidAirJump = gameControl.IsMidAirJump();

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
                            currentPos.Y >= groundY + WorldCharacterPhysics.FLIGHT_NORMAL_AIR_CLEARANCE;

        if (hasClearedAir &&
            now >= nextTakeoffAllowedTimestamp)
        {
            nextTakeoffAllowedTimestamp = now + (long)(TAKEOFF_COOLDOWN_SECONDS * Stopwatch.Frequency);

            if (GameControlService.TryStartFlight())
            {
                takeoffFailCount = 0;
                takeoffGroundY   = null;

                if (step.Action == NavigationActionKind.Fly)
                    recoveryClimbTargetY = currentPos.Y + RECOVERY_CLIMB_HEIGHT;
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

        var allowVertical = gameControl.IsDiving() || gameControl.IsFlying();
        var dxStart       = step.Start.X - currentPos.X;
        var dzStart       = step.Start.Z - currentPos.Z;
        var distToStartSq = allowVertical ?
                                Vector3.DistanceSquared(currentPos, step.Start) :
                                (dxStart * dxStart) + (dzStart * dzStart);
        var target = distToStartSq > 0.75f * 0.75f ?
                         step.Start :
                         step.End;

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = allowVertical;
        movement.Precision            = MIN_FINAL_TOLERANCE;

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
                recoveryClimbTargetY = null;
            else
                return currentPos with
                {
                    Y = climbY
                };
        }

        var target = step.End;

        if (gameControl.IsFlying() &&
            step.Action is NavigationActionKind.Land or NavigationActionKind.Walk or NavigationActionKind.Drop or NavigationActionKind.Jump)
        {
            var dx = target.X - currentPos.X;
            var dz = target.Z - currentPos.Z;

            if ((dx * dx) + (dz * dz) > 1f)
            {
                target.Y = step.Action == NavigationActionKind.Land ?
                               MathF.Max(currentPos.Y, target.Y + LAND_APPROACH_ALTITUDE) :
                               target.Y + LAND_APPROACH_ALTITUDE;
            }
            else
                target.Y -= LAND_DESCEND_OFFSET;
        }

        return target;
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
            return;

        if (stuckRetryCount > 0 &&
            HasRecoveredFromStuck(currentPos))
        {
            stuckRetryCount     = 0;
            stuckOriginPosition = null;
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
            return;

        TriggerRepath(currentPos, $"检测到位移停滞 ({stuckRetryCount + 1}/{MAX_STUCK_RETRIES})", true);
    }

    private void TriggerRepath
    (
        Vector3 currentPos,
        string  reason,
        bool    withAvoidance
    ) =>
        StartRepath(currentPos, reason, withAvoidance, true);

    private void TriggerTransitionRepath
    (
        Vector3 currentPos,
        string  reason
    ) =>
        StartRepath(currentPos, reason, false, false);

    private void StartRepath
    (
        Vector3 currentPos,
        string  reason,
        bool    withAvoidance,
        bool    countAsStuck
    )
    {
        if (activePath      == null ||
            pendingPlanTask != null)
            return;

        if (countAsStuck)
        {
            stuckRetryCount++;
            stuckOriginPosition ??= currentPos;

            if (stuckRetryCount > MAX_STUCK_RETRIES)
            {
                log.Warning($"[NavigationMoveExecutor] 连续重算已达上限 ({MAX_STUCK_RETRIES} 次)，停止导航: {reason}");
                StopInternal(NavigationPlanState.StuckAborted);
                return;
            }
        }

        var target = activePath.RequestedDestination;
        var tol    = activePath.DestinationTolerance;
        var mode   = activePath.RequestedMode;

        if (!CanPlanMove(dataStore.Current, mode, target, reason))
        {
            Stop();
            return;
        }

        if (countAsStuck)
            log.Warning($"[NavigationMoveExecutor] {reason}，触发重算，模式 = {mode}，目标 = {target:f2}");
        else
            log.Debug($"[NavigationMoveExecutor] {reason}，模式 = {mode}，目标 = {target:f2}");

        ResetStuckClock(currentPos);

        AvoidanceConstraint? avoidance = null;

        if (countAsStuck &&
            withAvoidance)
        {
            var avoidanceRadius = 1.5f + ((stuckRetryCount - 1) * 0.75f);
            avoidance = new(currentPos, MathF.Max(1.5f, avoidanceRadius));
        }

        pendingRepathCancelSource = new();
        pendingIsRepath           = true;
        pendingPlanTask           = navigationService.PlanAsync(currentPos, target, mode, tol, avoidance, pendingRepathCancelSource.Token);
    }

    private bool HasRecoveredFromStuck
    (
        Vector3 currentPos
    ) =>
        stuckOriginPosition is not { } origin ||
        Vector3.DistanceSquared(currentPos, origin) >= STUCK_RECOVERY_DISTANCE_SQ;

    private bool CanPlanMove
    (
        NavData?       current,
        NavigationMode mode,
        Vector3        destination,
        string?        repathReason
    )
    {
        if (current == null)
            return false;

        var prefix = repathReason != null ?
                         $"{repathReason}，" :
                         string.Empty;
        var startUnderwater = gameControl.IsDiving();
        var endUnderwater   = current.Ground?.DiveLayer.IsUnderwater(destination) == true;

        if (mode == NavigationMode.Ground)
        {
            if (startUnderwater)
            {
                log.Warning($"[NavigationMoveExecutor] {prefix}当前处于潜水状态，拒绝地面寻路请求");
                return false;
            }

            return current.Ground != null;
        }

        var involvesDive = startUnderwater ||
                           endUnderwater;

        if (involvesDive &&
            !gameControl.IsDiveUnlocked())
        {
            log.Warning($"[NavigationMoveExecutor] {prefix}尚未解锁潜水，拒绝水下或跨水面寻路请求");
            return false;
        }

        var pureUnderwater = startUnderwater &&
                             endUnderwater;

        if (mode == NavigationMode.Flight)
        {
            if (!pureUnderwater &&
                !gameControl.IsFlightZoneAllowed())
            {
                log.Warning($"[NavigationMoveExecutor] {prefix}当前区域不允许飞行，拒绝飞行寻路请求: Status={GameControlService.GetFlightAllowedStatus()}");
                return false;
            }

            return current.Flight != null;
        }

        return current.Ground != null ||
               current.Flight != null;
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
            return [];

        var result = new List<Vector3>(activePath.Steps.Count - activeStepIndex);

        for (var i = activeStepIndex; i < activePath.Steps.Count; ++i)
            result.Add(activePath.Steps[i].End);

        return result;
    }

    private void CancelPendingRepath()
    {
        var cts = pendingRepathCancelSource;
        pendingRepathCancelSource = null;

        if (cts == null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // ignored
        }

        cts.Dispose();
    }

    private void ResetHooks() =>
        movement.Enabled = false;
}
