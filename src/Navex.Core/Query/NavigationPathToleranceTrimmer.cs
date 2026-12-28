using System.Numerics;
using Navex.Core.Navigation.Enums;
using Navex.Core.Plan;

namespace Navex.Core.Query;

internal static class NavigationPathToleranceTrimmer
{
    public static NavigationPath Apply
    (
        NavigationPath path
    )
    {
        if (!path.Succeeded                 ||
            path.DestinationTolerance <= 0f ||
            path.Steps.Count          == 0)
            return path;

        var dest  = path.RequestedDestination;
        var tol   = path.DestinationTolerance;
        var tolSq = tol * tol;
        var steps = path.Steps;

        if (Vector3.DistanceSquared(steps[^1].End, dest) > tolSq)
            return path;

        for (var i = steps.Count - 1; i >= 0; --i)
        {
            var step = steps[i];

            if (step.Action.IsTransfer ||
                step.Action is NavigationActionKind.EnterDive or NavigationActionKind.ExitDive)
            {
                if (i == steps.Count - 1)
                    return path;

                var kept = CopyPrefix(steps, i + 1);
                return path with
                {
                    Status = PathfindStatus.ReachedWithinRange,
                    FinalDestination = kept[^1].End,
                    Steps = kept
                };
            }

            if (Vector3.DistanceSquared(step.Start, dest) <= tolSq)
            {
                if (i > 0)
                    continue;

                var stationaryAction = ResolveStationaryAction(step.Action);
                return path with
                {
                    Status = PathfindStatus.ReachedWithinRange,
                    FinalDestination = step.Start,
                    Steps = [new(stationaryAction, step.Start, step.Start)]
                };
            }

            var intersection = IntersectSegmentEnteringSphere(step.Start, step.End, dest, tolSq);

            if (Vector3.DistanceSquared(step.Start, intersection) <= MIN_TRIMMED_SEGMENT_SQ)
            {
                if (i > 0)
                {
                    var kept = CopyPrefix(steps, i);
                    return path with
                    {
                        Status = PathfindStatus.ReachedWithinRange,
                        FinalDestination = kept[^1].End,
                        Steps = kept
                    };
                }

                var stationaryAction = ResolveStationaryAction(step.Action);
                return path with
                {
                    Status = PathfindStatus.ReachedWithinRange,
                    FinalDestination = step.Start,
                    Steps = [new(stationaryAction, step.Start, step.Start)]
                };
            }

            var trimmedAction = step.Action == NavigationActionKind.Land ?
                                    NavigationActionKind.Fly :
                                    step.Action;

            if (i                                               == steps.Count - 1 &&
                trimmedAction                                   == step.Action     &&
                Vector3.DistanceSquared(intersection, step.End) <= MIN_TRIMMED_SEGMENT_SQ)
                return path;

            var trimmedSteps = CopyPrefix(steps, i, i + 1);
            trimmedSteps.Add
            (
                step with
                {
                    Action = trimmedAction,
                    End = intersection
                }
            );

            return path with
            {
                Status = PathfindStatus.ReachedWithinRange,
                FinalDestination = intersection,
                Steps = trimmedSteps
            };
        }

        return path;
    }

    private static List<NavigationStep> CopyPrefix
    (
        IReadOnlyList<NavigationStep> source,
        int                           count,
        int?                          capacity = null
    )
    {
        var list = new List<NavigationStep>(capacity ?? count);

        for (var i = 0; i < count; ++i)
            list.Add(source[i]);

        return list;
    }

    private static NavigationActionKind ResolveStationaryAction
    (
        NavigationActionKind action
    ) =>
        action == NavigationActionKind.Land ?
            NavigationActionKind.Fly :
            action;

    private static Vector3 IntersectSegmentEnteringSphere
    (
        Vector3 start,
        Vector3 end,
        Vector3 center,
        float   radiusSq
    )
    {
        var d = end - start;
        var a = Vector3.Dot(d, d);

        if (a <= 1e-8f)
            return start;

        var f            = start - center;
        var b            = 2f * Vector3.Dot(f, d);
        var c            = Vector3.Dot(f,      f) - radiusSq;
        var discriminant = MathF.Max(0f, (b                                 * b) - (4f * a * c));
        var t            = Math.Clamp((-b - MathF.Sqrt(discriminant)) / (2f * a), 0f, 1f);
        return start + (d * t);
    }

    #region 常量

    private const float MIN_TRIMMED_SEGMENT_SQ = 0.01f * 0.01f;

    #endregion
}
