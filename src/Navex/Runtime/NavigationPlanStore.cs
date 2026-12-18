using System.Numerics;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Runtime;

public sealed class NavigationPlanStore : IDisposable
{
    private const int MAX_PLAN_COUNT = 256;

    private sealed class PlanEntry
    (
        ulong                    id,
        long                     epoch,
        NavigationPlanState      state,
        Vector3?                 destination,
        CancellationTokenSource? planCancel
    )
    {
        public ulong ID { get; } = id;

        public long Epoch { get; } = epoch;

        public NavigationPlanState State { get; set; } = state;

        public PathfindStatus? PathStatus { get; set; }

        public NavigationPath? Path { get; set; }

        public Vector3? Destination { get; set; } = destination;

        public int CurrentStep { get; set; }

        public Vector3[]? PartialWaypoints { get; set; }

        public CancellationTokenSource? PlanCancel { get; set; } = planCancel;

        public bool IsProtected =>
            State is NavigationPlanState.Planning or NavigationPlanState.Moving or NavigationPlanState.Paused;
    }

    private readonly NavDataStore                                 dataStore;
    private readonly Lock                                         syncRoot = new();
    private readonly Dictionary<ulong, LinkedListNode<PlanEntry>> byID     = [];
    private readonly LinkedList<PlanEntry>                        lru      = [];

    private long nextPlanID;

    public NavigationPlanStore
    (
        NavDataStore dataStore
    )
    {
        this.dataStore                    =  dataStore;
        this.dataStore.SessionInvalidated += OnSessionInvalidated;
    }

    public void Dispose()
    {
        dataStore.SessionInvalidated -= OnSessionInvalidated;
        Clear();
    }

    public ulong CreatePending
    (
        CancellationTokenSource? planCancel,
        Vector3?                 requestedDestination,
        out long                 epoch
    )
    {
        lock (syncRoot)
        {
            epoch = dataStore.SessionEpoch;
            var id    = (ulong)Interlocked.Increment(ref nextPlanID);
            var entry = new PlanEntry(id, epoch, NavigationPlanState.Planning, requestedDestination, planCancel);
            var node  = lru.AddFirst(entry);
            byID[id] = node;
            EvictIfNeededLocked();
            return id;
        }
    }

    public void CompletePlanning
    (
        ulong          planID,
        long           expectedEpoch,
        NavigationPath path
    )
    {
        CancellationTokenSource? cancelToDispose;

        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return;

            var entry = node.Value;

            if (entry.Epoch != expectedEpoch          ||
                entry.Epoch != dataStore.SessionEpoch ||
                entry.State != NavigationPlanState.Planning)
                return;

            cancelToDispose   = entry.PlanCancel;
            entry.PlanCancel  = null;
            entry.PathStatus  = path.Status;
            entry.Destination = path.FinalDestination;

            if (path.Succeeded)
            {
                entry.State            = NavigationPlanState.Ready;
                entry.Path             = path;
                entry.CurrentStep      = 0;
                entry.PartialWaypoints = null;
            }
            else
            {
                entry.State       = NavigationPlanState.PlanFailed;
                entry.Path        = null;
                entry.CurrentStep = 0;

                if (path is { Status: PathfindStatus.Partial, Steps.Count: > 0 })
                {
                    var partial = new Vector3[path.Steps.Count];

                    for (var i = 0; i < path.Steps.Count; ++i)
                        partial[i] = path.Steps[i].End;

                    entry.PartialWaypoints = partial;
                }
                else
                    entry.PartialWaypoints = null;
            }

            TouchLocked(node);
        }

        cancelToDispose?.Dispose();
    }

    public void FailPlanning
    (
        ulong planID,
        long  expectedEpoch
    )
    {
        CancellationTokenSource? cancelToDispose;

        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return;

            var entry = node.Value;

            if (entry.Epoch != expectedEpoch          ||
                entry.Epoch != dataStore.SessionEpoch ||
                entry.State != NavigationPlanState.Planning)
                return;

            cancelToDispose        = entry.PlanCancel;
            entry.PlanCancel       = null;
            entry.State            = NavigationPlanState.PlanFailed;
            entry.PathStatus       = PathfindStatus.Failed;
            entry.Path             = null;
            entry.CurrentStep      = 0;
            entry.PartialWaypoints = null;
            TouchLocked(node);
        }

        cancelToDispose?.Dispose();
    }

    public bool TryBeginExecution
    (
        ulong               planID,
        out NavigationPath? path
    )
    {
        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
            {
                path = null;
                return false;
            }

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch    ||
                entry.State != NavigationPlanState.Ready ||
                entry.Path is not { Succeeded: true } readyPath)
            {
                path = null;
                return false;
            }

            entry.State       = NavigationPlanState.Moving;
            entry.CurrentStep = 0;
            TouchLocked(node);
            path = readyPath;
            return true;
        }
    }

    public bool TryBeginDirectExecution
    (
        ulong          planID,
        long           expectedEpoch,
        NavigationPath path
    )
    {
        CancellationTokenSource? cancelToDispose = null;
        var                      started         = false;

        lock (syncRoot)
        {
            if (byID.TryGetValue(planID, out var node))
            {
                var entry = node.Value;

                if (entry.Epoch == expectedEpoch          &&
                    entry.Epoch == dataStore.SessionEpoch &&
                    entry.State == NavigationPlanState.Planning)
                {
                    cancelToDispose   = entry.PlanCancel;
                    entry.PlanCancel  = null;
                    entry.PathStatus  = path.Status;
                    entry.Destination = path.FinalDestination;

                    if (path.Succeeded)
                    {
                        entry.State            = NavigationPlanState.Moving;
                        entry.Path             = path;
                        entry.CurrentStep      = 0;
                        entry.PartialWaypoints = null;
                        started                = true;
                    }
                    else
                    {
                        entry.State            = NavigationPlanState.PlanFailed;
                        entry.Path             = null;
                        entry.CurrentStep      = 0;
                        entry.PartialWaypoints = null;
                    }

                    TouchLocked(node);
                }
            }
        }

        cancelToDispose?.Dispose();
        return started;
    }

    public void UpdateExecution
    (
        ulong               planID,
        int                 currentStep,
        NavigationPlanState state
    )
    {
        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return;

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch)
                return;

            if (entry.State is not (NavigationPlanState.Moving or NavigationPlanState.Paused))
                return;

            entry.CurrentStep = currentStep;
            entry.State       = state;
        }
    }

    public void ReplaceActivePath
    (
        ulong          planID,
        NavigationPath repathedPath
    )
    {
        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return;

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch)
                return;

            if (entry.State is not (NavigationPlanState.Moving or NavigationPlanState.Paused))
                return;

            entry.Path             = repathedPath;
            entry.PathStatus       = repathedPath.Status;
            entry.Destination      = repathedPath.FinalDestination;
            entry.CurrentStep      = 0;
            entry.PartialWaypoints = null;
        }
    }

    public void CompleteExecution
    (
        ulong               planID,
        NavigationPlanState terminalState
    )
    {
        CancellationTokenSource? cancelToDispose;

        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return;

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch)
                return;

            if (entry.State is not (NavigationPlanState.Planning or NavigationPlanState.Moving or NavigationPlanState.Paused))
                return;

            cancelToDispose        = entry.PlanCancel;
            entry.PlanCancel       = null;
            entry.State            = terminalState;
            entry.Path             = null;
            entry.CurrentStep      = 0;
            entry.PartialWaypoints = null;
            TouchLocked(node);
        }

        CancelAndDispose(cancelToDispose);
    }

    public bool TryCancel
    (
        ulong    planID,
        out bool wasExecuting
    )
    {
        CancellationTokenSource? cancelToDispose = null;
        wasExecuting = false;

        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return false;

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch)
                return false;

            switch (entry.State)
            {
                case NavigationPlanState.Planning:
                    cancelToDispose  = entry.PlanCancel;
                    entry.PlanCancel = null;
                    entry.State      = NavigationPlanState.Canceled;
                    entry.Path       = null;
                    break;

                case NavigationPlanState.Ready:
                    entry.State = NavigationPlanState.Canceled;
                    entry.Path  = null;
                    break;

                case NavigationPlanState.Moving:
                case NavigationPlanState.Paused:
                    entry.State       = NavigationPlanState.Canceled;
                    entry.Path        = null;
                    entry.CurrentStep = 0;
                    wasExecuting      = true;
                    break;

                default:
                    return false;
            }

            TouchLocked(node);
        }

        CancelAndDispose(cancelToDispose);
        return true;
    }

    public NavigationPlanInfo GetInfo
    (
        ulong planID
    )
    {
        if (planID == 0UL)
            return NavigationPlanInfo.Invalid;

        lock (syncRoot)
        {
            if (!byID.TryGetValue(planID, out var node))
                return NavigationPlanInfo.Invalid;

            var entry = node.Value;

            if (entry.Epoch != dataStore.SessionEpoch)
                return NavigationPlanInfo.Invalid;

            TouchLocked(node);

            if (entry.Path is { } path)
            {
                var totalSteps = path.Steps.Count;
                var stepIdx    = Math.Clamp(entry.CurrentStep, 0, totalSteps);
                NavigationActionKind? currentAction = stepIdx < totalSteps ?
                                                          path.Steps[stepIdx].Action :
                                                          null;
                var waypoints = new List<Vector3>(Math.Max(0, totalSteps - stepIdx));

                for (var i = stepIdx; i < totalSteps; ++i)
                    waypoints.Add(path.Steps[i].End);

                return new
                (
                    entry.State,
                    entry.PathStatus,
                    stepIdx,
                    totalSteps,
                    currentAction,
                    entry.Destination,
                    waypoints
                );
            }

            var partialWaypoints = entry.PartialWaypoints is { Length: > 0 } partial ?
                                       new List<Vector3>(partial) :
                                       [];

            return new
            (
                entry.State,
                entry.PathStatus,
                0,
                partialWaypoints.Count,
                null,
                entry.Destination,
                partialWaypoints
            );
        }
    }

    public void Release
    (
        ulong planID
    )
    {
        CancellationTokenSource? cancelToDispose;

        lock (syncRoot)
        {
            if (!byID.Remove(planID, out var node))
                return;

            cancelToDispose       = node.Value.PlanCancel;
            node.Value.PlanCancel = null;
            lru.Remove(node);
        }

        CancelAndDispose(cancelToDispose);
    }

    public void Clear()
    {
        List<CancellationTokenSource>? toCancel = null;

        lock (syncRoot)
        {
            foreach (var entry in lru)
            {
                if (entry.PlanCancel == null)
                    continue;

                toCancel ??= [];
                toCancel.Add(entry.PlanCancel);
                entry.PlanCancel = null;
            }

            byID.Clear();
            lru.Clear();
        }

        if (toCancel == null)
            return;

        foreach (var cts in toCancel)
            CancelAndDispose(cts);
    }

    private void OnSessionInvalidated
    (
        long epoch
    ) =>
        Clear();

    private void TouchLocked
    (
        LinkedListNode<PlanEntry> node
    )
    {
        if (lru.First == node)
            return;

        lru.Remove(node);
        lru.AddFirst(node);
    }

    private void EvictIfNeededLocked()
    {
        while (byID.Count > MAX_PLAN_COUNT)
        {
            var victim = lru.Last;

            while (victim is { Value.IsProtected: true })
                victim = victim.Previous;

            if (victim == null)
                break;

            lru.Remove(victim);
            byID.Remove(victim.Value.ID);
        }
    }

    private static void CancelAndDispose
    (
        CancellationTokenSource? cts
    )
    {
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
}
