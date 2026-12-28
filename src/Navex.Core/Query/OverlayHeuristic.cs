using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Navex.Core.Query;

internal readonly struct OverlayHeuristic
{
    internal readonly record struct PortalEdge
    (
        Vector3 EntryPoint,
        Vector3 ExitPoint,
        float   Cost
    );

    private readonly record struct PortalEntry
    (
        Vector3 EntryPoint,
        float   RemainingCost
    ) : IComparable<PortalEntry>
    {
        public int CompareTo
        (
            PortalEntry other
        ) =>
            RemainingCost.CompareTo(other.RemainingCost);
    }

    private readonly Vector3       goal;
    private readonly PortalEntry[] portals;

    private OverlayHeuristic
    (
        Vector3       goal,
        PortalEntry[] portals
    )
    {
        this.goal    = goal;
        this.portals = portals;
    }

    public static OverlayHeuristic Build
    (
        ReadOnlySpan<PortalEdge> edges,
        Vector3                  goal
    )
    {
        var count = edges.Length;

        if (count == 0)
            return new(goal, []);

        var remaining = ArrayPool<float>.Shared.Rent(count);
        var settled   = ArrayPool<bool>.Shared.Rent(count);
        var useful    = ArrayPool<PortalEntry>.Shared.Rent(count);

        try
        {
            for (var i = 0; i < count; ++i)
            {
                remaining[i] = edges[i].Cost + Vector3.Distance(edges[i].ExitPoint, goal);
                settled[i]   = false;
            }

            for (var step = 0; step < count; ++step)
            {
                var bestIndex = -1;
                var bestCost  = float.PositiveInfinity;

                for (var i = 0; i < count; ++i)
                {
                    if (settled[i] ||
                        remaining[i] >= bestCost)
                        continue;

                    bestCost  = remaining[i];
                    bestIndex = i;
                }

                if (bestIndex < 0)
                    break;

                settled[bestIndex] = true;
                var targetEntry = edges[bestIndex].EntryPoint;

                for (var i = 0; i < count; ++i)
                {
                    if (settled[i])
                        continue;

                    var baseCost = edges[i].Cost + bestCost;

                    if (baseCost >= remaining[i])
                        continue;

                    var candidate = baseCost + Vector3.Distance(edges[i].ExitPoint, targetEntry);

                    if (candidate < remaining[i])
                        remaining[i] = candidate;
                }
            }

            var usefulCount = 0;

            for (var i = 0; i < count; ++i)
            {
                var rem = remaining[i];

                if (rem + USEFUL_EPSILON < Vector3.Distance(edges[i].EntryPoint, goal))
                    useful[usefulCount++] = new(edges[i].EntryPoint, rem);
            }

            if (usefulCount == 0)
                return new(goal, []);

            Array.Sort(useful, 0, usefulCount);

            var keptCount = 0;

            for (var i = 0; i < usefulCount; ++i)
            {
                var candidate = useful[i];
                var dominated = false;

                for (var j = 0; j < keptCount; ++j)
                {
                    var kept  = useful[j];
                    var delta = candidate.RemainingCost - kept.RemainingCost;

                    if (Vector3.DistanceSquared(candidate.EntryPoint, kept.EntryPoint) <= delta * delta)
                    {
                        dominated = true;
                        break;
                    }
                }

                if (!dominated)
                    useful[keptCount++] = candidate;
            }

            var result = new PortalEntry[keptCount];
            Array.Copy(useful, result, keptCount);
            return new(goal, result);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(remaining);
            ArrayPool<bool>.Shared.Return(settled);
            ArrayPool<PortalEntry>.Shared.Return(useful);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Evaluate
    (
        Vector3 position
    )
    {
        var best = Vector3.Distance(position, goal);

        foreach (ref readonly var portal in portals.AsSpan())
        {
            if (portal.RemainingCost >= best)
                break;

            var maxDist = best - portal.RemainingCost;
            var distSq  = Vector3.DistanceSquared(position, portal.EntryPoint);

            if (distSq < maxDist * maxDist)
                best = portal.RemainingCost + MathF.Sqrt(distSq);
        }

        return best;
    }

    #region 常量

    private const float USEFUL_EPSILON = 1e-3f;

    #endregion
}
