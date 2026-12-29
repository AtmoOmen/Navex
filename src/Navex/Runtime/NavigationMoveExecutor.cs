using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Navex.Core.Data;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;
using Navex.Core.Query;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;
using Navex.Runtime.Execution;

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
    private readonly LocomotionReconciler reconciler = new(dataStore, worldState, gameControl, movement, log);

    private readonly MountPreparer mountPreparer = new(gameControl, log);

    private NavigationPath? activePath;

    private ulong currentPlanID;

    private long pendingPlanEpoch;

    private bool pendingIsRepath;

    private bool pendingAllowAutoMount;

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
            reconciler.JumpPhaseName,
            stuckRetryCount,
            reconciler.TakeoffFailCount,
            reconciler.JumpFailCount,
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
        NavigationMode mode           = NavigationMode.Hybrid,
        float          tolerance      = 0f,
        bool           allowAutoMount = false
    )
    {
        var start   = worldState.ReferencePosition;
        var current = dataStore.Current;

        if (!CanPlanMove(current, mode, destination, null))
            return 0UL;

        var resolvedTolerance = MathF.Max(0f, tolerance);

        return StartManagedMovePlan
        (
            destination,
            allowAutoMount,
            cancel => navigationService.PlanAsync(start, destination, mode, resolvedTolerance, null, cancel),
            $"[NavigationMoveExecutor] 开始算路: Start={start:f2}, Target={destination:f2}, Dist={Vector3.Distance(start, destination):f1}, Mode={mode}, HasFlight={current!.Flight != null}, AllowFlight={gameControl.IsFlightZoneAllowed()}, Diving={gameControl.IsDiving()}, Tol={resolvedTolerance:f2}"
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

        if (mountPreparer.IsActive)
        {
            ResetHooks();

            if (mountPreparer.Update(configStore.Current.PreferredMountID))
            {
                ResetStuckClock(currentPos);
                previousPosition = currentPos;
                return;
            }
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
            reconciler.HasPostTransferDomainMismatch(step))
        {
            ResetHooks();
            TriggerTransitionRepath(currentPos, "传送后移动域变化，衔接后续路径");
            return;
        }

        var driveResult = reconciler.Drive(activePath.Steps, activeStepIndex, currentPos, prevPos);

        if (driveResult.IsCompleted)
        {
            var wasTransfer = step.Action.IsTransfer;
            CompleteActiveStep(step, currentPos);

            if (activePath      == null ||
                activeStepIndex >= activePath.Steps.Count)
            {
                StopInternal(NavigationPlanState.Arrived);
                return;
            }

            if (!wasTransfer ||
                !reconciler.HasPostTransferDomainMismatch(activePath.Steps[activeStepIndex]))
                return;

            ResetHooks();
            TriggerTransitionRepath(currentPos, "传送后移动域变化，衔接后续路径");
            return;
        }

        if (driveResult.StopExecution)
        {
            Stop();
            return;
        }

        if (driveResult.RepathReason != null)
        {
            TriggerRepath(currentPos, driveResult.RepathReason, driveResult.RepathWithAvoidance);
            return;
        }

        if (driveResult.PauseStuckTimer ||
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
        bool                                          allowAutoMount,
        Func<CancellationToken, Task<NavigationPath>> startPlan,
        string                                        logMessage
    )
    {
        StopInternal(NavigationPlanState.Canceled);
        observedSessionEpoch  = dataStore.SessionEpoch;
        isPaused              = false;
        pendingIsRepath       = false;
        pendingAllowAutoMount = allowAutoMount;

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
        pendingPlanTask       = null;
        pendingIsRepath       = false;
        pendingAllowAutoMount = false;
        pendingPlanEpoch      = 0L;
        currentPlanID         = 0UL;
        activePath            = null;
        activeStepIndex       = 0;
        isPaused              = false;
        previousPosition      = null;
        stuckRetryCount       = 0;
        stuckOriginPosition   = null;
        bestStepDistanceSq    = null;
        mountPreparer.Reset();
        reconciler.ResetAll();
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
                        var allowAutoMount = pendingAllowAutoMount;
                        pendingAllowAutoMount = false;
                        stuckRetryCount       = 0;
                        stuckOriginPosition   = null;
                        BeginPath(result);

                        if (allowAutoMount)
                            mountPreparer.TryBegin(result, worldState.ReferencePosition, configStore.Current.PreferredMountID);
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

                    if (isRepath ||
                        planID == 0UL)
                        return;

                    planStore.CompletePlanning(planID, planEpoch, result);
                    currentPlanID = 0UL;
                }
            }
            else if (completedTask.IsFaulted)
            {
                log.Warning($"[NavigationMoveExecutor] 算路任务失败: {completedTask.Exception?.GetBaseException().Message}");

                if (isRepath ||
                    planID == 0UL)
                    return;

                planStore.FailPlanning(planID, planEpoch);
                currentPlanID = 0UL;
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
        activePath         = path;
        activeStepIndex    = 0;
        previousPosition   = startPos;
        bestStepDistanceSq = null;
        reconciler.ResetAll();
        ResetStuckClock(startPos);
    }

    private bool AdvanceCompletedSteps
    (
        Vector3 currentPos,
        Vector3 prevPos
    )
    {
        if (activePath == null)
            return false;

        var previousStepIndex = activeStepIndex;
        var completedTransfer = false;

        while (activeStepIndex < activePath.Steps.Count)
        {
            var step = activePath.Steps[activeStepIndex];

            if (ContinuousPathFollower.IsContinuousAction(step.Action))
            {
                var nextIndex = ContinuousPathFollower.AdvanceCompletedSteps(activePath.Steps, activeStepIndex, gameControl, currentPos, prevPos);

                if (nextIndex > activeStepIndex)
                {
                    activeStepIndex    = nextIndex;
                    bestStepDistanceSq = null;

                    if (HasRecoveredFromStuck(currentPos))
                    {
                        stuckRetryCount     = 0;
                        stuckOriginPosition = null;
                    }

                    reconciler.ResetAll();
                    ResetStuckClock(currentPos);
                    continue;
                }
            }

            var skippedTransferIndex = FindCompletedUpcomingTransferStep(currentPos);

            if (skippedTransferIndex < 0)
                break;

            completedTransfer   = true;
            activeStepIndex     = skippedTransferIndex + 1;
            bestStepDistanceSq  = null;
            stuckRetryCount     = 0;
            stuckOriginPosition = null;
            reconciler.ResetAll();
            ResetStuckClock(currentPos);
        }

        if (activeStepIndex != previousStepIndex)
            NotifyPlanExecutionProgress();

        return completedTransfer;
    }

    private void CompleteActiveStep
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        activeStepIndex++;
        bestStepDistanceSq = null;

        if (step.Action.IsTransfer                                                         ||
            step.Action is NavigationActionKind.EnterDive or NavigationActionKind.ExitDive ||
            HasRecoveredFromStuck(currentPos))
        {
            stuckRetryCount     = 0;
            stuckOriginPosition = null;
        }

        reconciler.ResetAll();
        ResetStuckClock(currentPos);
        NotifyPlanExecutionProgress();
    }

    private void NotifyPlanExecutionProgress()
    {
        if (currentPlanID == 0UL)
            return;

        planStore.UpdateExecution
        (
            currentPlanID,
            activeStepIndex,
            isPaused ?
                NavigationPlanState.Paused :
                NavigationPlanState.Moving
        );
    }

    private int FindCompletedUpcomingTransferStep
    (
        Vector3 currentPos
    )
    {
        if (activePath == null)
            return -1;

        var maxIndex = Math.Min(activePath.Steps.Count - 1, activeStepIndex + 2);

        for (var i = activeStepIndex + 1; i <= maxIndex; ++i)
        {
            var candidate = activePath.Steps[i];

            if (!candidate.Action.IsTransfer)
                continue;

            if (TransferStepDriver.IsTransferReached(candidate, currentPos))
                return i;
        }

        return -1;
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
                           MathF.Sqrt(bestDistSq) - MathF.Sqrt(stepDistSq) >= ExecutionTuning.STUCK_MIN_PROGRESS;

        if (improvedGoal)
        {
            bestStepDistanceSq = stepDistSq;
            ResetStuckClock(currentPos);
            return;
        }

        const float MIN_MOVE_SQ = ExecutionTuning.STUCK_MIN_PROGRESS * ExecutionTuning.STUCK_MIN_PROGRESS;

        if (Vector3.DistanceSquared(currentPos, lastProgressPosition) >= MIN_MOVE_SQ &&
            stepDistSq                                                < bestStepDistanceSq)
        {
            bestStepDistanceSq = stepDistSq;
            ResetStuckClock(currentPos);
            return;
        }

        var stuckSeconds = MathF.Max(ExecutionTuning.MIN_STUCK_DETECTION_SECONDS, configStore.Current.UnstuckDetectionSeconds);
        var elapsedSec   = Stopwatch.GetElapsedTime(lastProgressTimestamp).TotalSeconds;

        if (elapsedSec < stuckSeconds)
            return;

        TriggerRepath(currentPos, $"检测到位移停滞 ({stuckRetryCount + 1}/{ExecutionTuning.MAX_STUCK_RETRIES})", true);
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

            if (stuckRetryCount > ExecutionTuning.MAX_STUCK_RETRIES)
            {
                log.Warning($"[NavigationMoveExecutor] 连续重算已达上限 ({ExecutionTuning.MAX_STUCK_RETRIES} 次)，停止导航: {reason}");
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
            var avoidanceRadius = ExecutionTuning.AVOIDANCE_BASE_RADIUS + ((stuckRetryCount - 1) * ExecutionTuning.AVOIDANCE_RETRY_INCREMENT);
            avoidance = new(currentPos, MathF.Max(ExecutionTuning.AVOIDANCE_BASE_RADIUS, avoidanceRadius));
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
        Vector3.DistanceSquared(currentPos, origin) >= ExecutionTuning.STUCK_RECOVERY_DISTANCE * ExecutionTuning.STUCK_RECOVERY_DISTANCE;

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
            if (!startUnderwater)
                return current.Ground != null;

            log.Warning($"[NavigationMoveExecutor] {prefix}当前处于潜水状态，拒绝地面寻路请求");
            return false;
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

        if (mode != NavigationMode.Flight)
        {
            return current.Ground != null ||
                   current.Flight != null;
        }

        if (pureUnderwater ||
            gameControl.IsFlightZoneAllowed())
            return current.Flight != null;

        log.Warning($"[NavigationMoveExecutor] {prefix}当前区域不允许飞行，拒绝飞行寻路请求: Status={GameControlService.GetFlightAllowedStatus()}");
        return false;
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
