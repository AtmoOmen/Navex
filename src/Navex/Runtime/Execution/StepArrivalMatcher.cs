using System.Numerics;
using Navex.Core.Geometry;
using Navex.Core.Plan;
using Navex.Core.World;

namespace Navex.Runtime.Execution;

internal static class StepArrivalMatcher
{
    public enum CaptureKind
    {
        Normal,
        SharpCorner,
        RunBoundary,
        JumpHandoff,
        FinalDestination
    }

    public static bool IsReached3D
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        CaptureKind    captureKind
    )
    {
        var frameStep = Vector3.Distance(prevPos, currentPos);
        var radius    = ResolveCaptureRadius(frameStep, captureKind);

        if (Vector3.DistanceSquared(currentPos, step.End) <= radius * radius)
            return true;

        if (WaypointProgressionMath.DistanceToLineSegment(step.End, prevPos, currentPos) <= radius)
            return true;

        if (IsBoundaryCapture(captureKind))
            return false;

        var segDir = step.End - step.Start;
        var maxLateral = captureKind == CaptureKind.SharpCorner ?
                             radius :
                             ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE;

        return segDir.LengthSquared()                                                          > SEGMENT_EPSILON_SQ &&
               Vector3.Dot(currentPos - step.End, segDir)                                      >= 0f                &&
               WaypointProgressionMath.DistanceToLineSegment(currentPos, step.Start, step.End) <= maxLateral;
    }

    public static bool IsReachedGround
    (
        NavigationStep  step,
        Vector3         resolvedEnd,
        NavigationStep? nextStep,
        Vector3         currentPos,
        Vector3         prevPos,
        CaptureKind     captureKind,
        float           maxBelowTarget,
        float           maxAboveTarget,
        bool            allowLandingHandoff
    )
    {
        var verticalDelta = resolvedEnd.Y - currentPos.Y;

        if (verticalDelta  > maxBelowTarget ||
            -verticalDelta > maxAboveTarget)
            return false;

        var frameStep = DistanceXZ(prevPos, currentPos);
        var radius    = ResolveCaptureRadius(frameStep, captureKind);

        if (DistanceXZSquared(resolvedEnd, currentPos) <= radius * radius)
            return true;

        var flatEnd = resolvedEnd with
        {
            Y = 0f
        };
        var flatPrev = prevPos with
        {
            Y = 0f
        };
        var flatCurr = currentPos with
        {
            Y = 0f
        };

        if (WaypointProgressionMath.DistanceToLineSegment(flatEnd, flatPrev, flatCurr) <= radius)
            return true;

        if (IsBoundaryCapture(captureKind))
            return false;

        var flatStart = step.Start with
        {
            Y = 0f
        };
        var segDir = flatEnd - flatStart;
        var maxLateral = captureKind == CaptureKind.SharpCorner ?
                             radius :
                             WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

        if (segDir.LengthSquared()                                                      > SEGMENT_EPSILON_SQ &&
            Vector3.Dot(flatCurr - flatEnd, segDir)                                     >= 0f                &&
            WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= maxLateral)
            return true;

        return allowLandingHandoff  &&
               nextStep is { } next &&
               IsLandingHandoffToNextStep(flatEnd, segDir, next.Start, next.End, flatCurr);
    }

    public static float DistanceXZ
    (
        Vector3 a,
        Vector3 b
    ) =>
        MathF.Sqrt(DistanceXZSquared(a, b));

    public static float DistanceXZSquared
    (
        Vector3 a,
        Vector3 b
    )
    {
        var dx = b.X - a.X;
        var dz = b.Z - a.Z;
        return (dx * dx) + (dz * dz);
    }

    private static bool IsBoundaryCapture
    (
        CaptureKind captureKind
    ) =>
        captureKind is CaptureKind.RunBoundary or CaptureKind.JumpHandoff or CaptureKind.FinalDestination;

    private static float ResolveCaptureRadius
    (
        float       frameStep,
        CaptureKind captureKind
    ) =>
        captureKind switch
        {
            CaptureKind.FinalDestination => ExecutionTuning.FINAL_STOP_RADIUS,
            CaptureKind.JumpHandoff      => WorldCharacterPhysics.COLLISION_SPHERE_RADIUS,
            CaptureKind.RunBoundary => Math.Clamp
            (
                MathF.Max(ExecutionTuning.FINAL_STOP_RADIUS, frameStep),
                ExecutionTuning.FINAL_STOP_RADIUS,
                ExecutionTuning.BOUNDARY_CAPTURE_MAX_RADIUS
            ),
            CaptureKind.SharpCorner => Math.Clamp
            (
                MathF.Max(ExecutionTuning.CORNER_CAPTURE_MIN_RADIUS, frameStep * 1.25f),
                ExecutionTuning.CORNER_CAPTURE_MIN_RADIUS,
                ExecutionTuning.CORNER_CAPTURE_MAX_RADIUS
            ),
            _ => WorldCharacterPhysics.COLLISION_SPHERE_RADIUS
        };

    private static bool IsLandingHandoffToNextStep
    (
        Vector3 flatEnd,
        Vector3 flatSegDir,
        Vector3 nextStart,
        Vector3 nextEnd,
        Vector3 flatCurr
    )
    {
        if (flatSegDir.LengthSquared()                  <= SEGMENT_EPSILON_SQ ||
            Vector3.Dot(flatCurr - flatEnd, flatSegDir) < 0f)
            return false;

        var flatNextStart = nextStart with
        {
            Y = 0f
        };
        var flatNextEnd = nextEnd with
        {
            Y = 0f
        };

        if (WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatNextStart, flatNextEnd) <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f)
            return true;

        return Vector3.DistanceSquared(flatCurr, flatEnd)     <= LANDING_OVERSHOOT_HANDOFF_RADIUS * LANDING_OVERSHOOT_HANDOFF_RADIUS &&
               Vector3.DistanceSquared(flatCurr, flatNextEnd) < Vector3.DistanceSquared(flatEnd, flatNextEnd);
    }

    #region 常量

    private const float SEGMENT_EPSILON_SQ = 1e-4f;

    private const float LANDING_OVERSHOOT_HANDOFF_RADIUS = 4.0f;

    #endregion
}
