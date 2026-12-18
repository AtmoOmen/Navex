using System.Collections.Concurrent;
using Navex.Core.Plan;

namespace Navex.Runtime;

public sealed class NavigationPlanStore : IDisposable
{
    private readonly record struct StoredPlan
    (
        long           Epoch,
        NavigationPath Path
    );

    private readonly NavDataStore                            dataStore;
    private readonly ConcurrentDictionary<ulong, StoredPlan> plans = new();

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
        plans.Clear();
    }

    public ulong Store
    (
        NavigationPath path
    )
    {
        var epoch = dataStore.SessionEpoch;
        var id    = (ulong)Interlocked.Increment(ref nextPlanID);
        plans[id] = new(epoch, path);
        return id;
    }

    public bool TryConsume
    (
        ulong               planID,
        out NavigationPath? path
    )
    {
        if (!plans.TryRemove(planID, out var stored) ||
            stored.Epoch != dataStore.SessionEpoch)
        {
            path = null;
            return false;
        }

        path = stored.Path;
        return true;
    }

    public void Release
    (
        ulong planID
    ) =>
        plans.TryRemove(planID, out _);

    public void Clear() =>
        plans.Clear();

    private void OnSessionInvalidated
    (
        long epoch
    ) =>
        plans.Clear();
}
