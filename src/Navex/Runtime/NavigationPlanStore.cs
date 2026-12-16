using System.Collections.Concurrent;
using Navex.Core.Plan;

namespace Navex.Runtime;

public sealed class NavigationPlanStore
{
    private readonly ConcurrentDictionary<ulong, NavigationPath> plans = new();

    private long nextPlanID;

    public ulong Store
    (
        NavigationPath path
    )
    {
        var id = (ulong)Interlocked.Increment(ref nextPlanID);
        plans[id] = path;
        return id;
    }

    public bool TryConsume
    (
        ulong               planID,
        out NavigationPath? path
    ) =>
        plans.TryRemove(planID, out path);

    public void Release
    (
        ulong planID
    ) =>
        plans.TryRemove(planID, out _);

    public void Clear() =>
        plans.Clear();
}
