using System.Numerics;
using Navex.Core.Geometry;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal static class ContinuousPathFollower
{
    public static bool IsContinuousAction
    (
        NavigationActionKind action
    ) =>
        action is NavigationActionKind.Walk or NavigationActionKind.Drop or NavigationActionKind.Fly or NavigationActionKind.DiveMove;

    public static bool IsAerialContinuousAction
    (
        NavigationActionKind action
    ) =>
        action is NavigationActionKind.Fly or NavigationActionKind.DiveMove;

    public static int FindContiguousRunEnd
    (
        IReadOnlyList<NavigationStep> steps,
        int                           startIndex
    )
    {
        var firstAction = steps[startIndex].Action;

        if (!IsContinuousAction(firstAction))
            return startIndex;

        var endIndex = startIndex;

        while (endIndex + 1 < steps.Count &&
               ShareContinuousDomain(firstAction, steps[endIndex + 1].Action))
            endIndex++;

        return endIndex;
    }

    public static int AdvanceCompletedSteps
    (
        IReadOnlyList<NavigationStep> steps,
        int                           startIndex,
        GameControlService            gameControl,
        Vector3                       currentPos,
        Vector3                       prevPos
    )
    {
        var index    = startIndex;
        var runEnd   = FindContiguousRunEnd(steps, startIndex);
        var isAerial = IsAerialContinuousAction(steps[startIndex].Action);

        while (index <= runEnd)
        {
            var isBoundary    = index == runEnd;
            var isFinal       = index == steps.Count - 1;
            var isSharpCorner = !isBoundary && IsSharpCorner(steps, index, isAerial);
            var isJumpHandoff = isBoundary  && !isFinal && steps[index + 1].Action == NavigationActionKind.Jump;
            NavigationStep? nextStep = !isBoundary ?
                                           steps[index + 1] :
                                           null;

            if (!IsStepReached(steps[index], nextStep, gameControl, currentPos, prevPos, isAerial, isBoundary, isFinal, isSharpCorner, isJumpHandoff))
                break;

            index++;
        }

        return index;
    }

    public static Vector3 ComputeSteeringDirection
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeIndex,
        Vector3                       currentPos,
        float                         currentSpeed
    )
    {
        var isAerial  = IsAerialContinuousAction(steps[activeIndex].Action);
        var runEnd    = FindContiguousRunEnd(steps, activeIndex);
        var lookahead = ResolveLookaheadDistance(currentSpeed, isAerial);

        var target = ComputeLookaheadPoint(steps, activeIndex, runEnd, currentPos, lookahead, isAerial);
        var dir    = target - currentPos;

        if (!isAerial)
            dir.Y = 0f;

        return dir;
    }

    private static float ResolveLookaheadDistance
    (
        float currentSpeed,
        bool  isAerial
    )
    {
        if (currentSpeed <= 0.1f)
            return isAerial ?
                       ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE :
                       ExecutionTuning.GROUND_LOOKAHEAD_DISTANCE;

        var scaled = currentSpeed * ExecutionTuning.LOOKAHEAD_TIME_SECONDS;

        return isAerial ?
                   Math.Clamp(scaled, ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE,     ExecutionTuning.MAX_AERIAL_LOOKAHEAD_DISTANCE) :
                   Math.Clamp(scaled, ExecutionTuning.MIN_GROUND_LOOKAHEAD_DISTANCE, ExecutionTuning.MAX_GROUND_LOOKAHEAD_DISTANCE);
    }

    private static bool ShareContinuousDomain
    (
        NavigationActionKind a,
        NavigationActionKind b
    )
    {
        if (a is NavigationActionKind.Walk or NavigationActionKind.Drop)
            return b is NavigationActionKind.Walk or NavigationActionKind.Drop;

        return a == b;
    }

    private static bool IsSharpCorner
    (
        IReadOnlyList<NavigationStep> steps,
        int                           index,
        bool                          isAerial
    )
    {
        var curr = steps[index];
        var next = steps[index + 1];

        var dirA = curr.End - curr.Start;
        var dirB = next.End - next.Start;

        if (!isAerial)
        {
            dirA.Y = 0f;
            dirB.Y = 0f;
        }

        var lenSqA = dirA.LengthSquared();
        var lenSqB = dirB.LengthSquared();

        if (lenSqA <= SEGMENT_EPSILON_SQ ||
            lenSqB <= SEGMENT_EPSILON_SQ)
            return false;

        var cosAngle = Vector3.Dot(dirA, dirB) / MathF.Sqrt(lenSqA * lenSqB);
        return cosAngle < CornerClampCos;
    }

    private static bool IsStepReached
    (
        NavigationStep     step,
        NavigationStep?    nextStep,
        GameControlService gameControl,
        Vector3            currentPos,
        Vector3            prevPos,
        bool               isAerial,
        bool               isBoundary,
        bool               isFinal,
        bool               isSharpCorner,
        bool               isJumpHandoff
    )
    {
        if (isAerial)
        {
            return step.Action switch
            {
                NavigationActionKind.Fly when !gameControl.IsFlying()      && !isFinal => false,
                NavigationActionKind.DiveMove when !gameControl.IsDiving() && !isFinal => false,
                _ => Is3DStepReached(step, currentPos, prevPos, isBoundary, isFinal, isSharpCorner)
            };
        }

        if (isFinal &&
            gameControl.IsFlying())
            return false;

        if (step.Action == NavigationActionKind.Drop &&
            gameControl.IsJumping())
            return false;

        var targetPos = ProjectGroundPoint(step.End);
        return IsGroundStepReached(step, nextStep, targetPos, currentPos, prevPos, isBoundary, isFinal, isSharpCorner, isJumpHandoff);
    }

    private static bool Is3DStepReached
    (
        NavigationStep step,
        Vector3        currentPos,
        Vector3        prevPos,
        bool           isBoundary,
        bool           isFinal,
        bool           isSharpCorner
    )
    {
        var frameStep = Vector3.Distance(prevPos, currentPos);
        var radius    = ResolveCaptureRadius(frameStep, isBoundary, isFinal, isSharpCorner, false);

        if (Vector3.DistanceSquared(currentPos, step.End) <= radius * radius)
            return true;

        if (WaypointProgressionMath.DistanceToLineSegment(step.End, prevPos, currentPos) <= radius)
            return true;

        if (isBoundary)
            return false;

        var segDir = step.End - step.Start;
        var maxLateral = isSharpCorner ?
                             radius :
                             ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE;

        return segDir.LengthSquared()                                                          > SEGMENT_EPSILON_SQ &&
               Vector3.Dot(currentPos - step.End, segDir)                                      >= 0f                &&
               WaypointProgressionMath.DistanceToLineSegment(currentPos, step.Start, step.End) <= maxLateral;
    }

    private static bool IsGroundStepReached
    (
        NavigationStep  step,
        NavigationStep? nextStep,
        Vector3         end,
        Vector3         currentPos,
        Vector3         prevPos,
        bool            isBoundary,
        bool            isFinal,
        bool            isSharpCorner,
        bool            isJumpHandoff
    )
    {
        var verticalDelta = end.Y - currentPos.Y;

        if (verticalDelta  > ExecutionTuning.GROUND_STEP_UPWARD_TOLERANCE ||
            -verticalDelta > WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
            return false;

        var frameStep = Distance(prevPos, currentPos, false);
        var radius    = ResolveCaptureRadius(frameStep, isBoundary, isFinal, isSharpCorner, isJumpHandoff);

        var dx = end.X - currentPos.X;
        var dz = end.Z - currentPos.Z;

        if ((dx * dx) + (dz * dz) <= radius * radius)
            return true;

        var flatEnd = end with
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

        if (isBoundary)
            return false;

        var flatStart = step.Start with
        {
            Y = 0f
        };
        var segDir = flatEnd - flatStart;
        var maxLateral = isSharpCorner ?
                             radius :
                             WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

        if (segDir.LengthSquared()                                                      > SEGMENT_EPSILON_SQ &&
            Vector3.Dot(flatCurr - flatEnd, segDir)                                     >= 0f                &&
            WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= maxLateral)
            return true;

        return step.Action == NavigationActionKind.Drop &&
               nextStep is { } next                     &&
               IsLandingHandoffToNextStep(flatEnd, segDir, next.Start, next.End, flatCurr);
    }

    public static bool IsLandingHandoffToNextStep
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

    private static float ResolveCaptureRadius
    (
        float frameStep,
        bool  isBoundary,
        bool  isFinal,
        bool  isSharpCorner,
        bool  isJumpHandoff
    )
    {
        if (isFinal)
            return ExecutionTuning.FINAL_STOP_RADIUS;

        if (isJumpHandoff)
            return WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;

        if (isBoundary)
        {
            return Math.Clamp
            (
                MathF.Max(ExecutionTuning.FINAL_STOP_RADIUS, frameStep),
                ExecutionTuning.FINAL_STOP_RADIUS,
                ExecutionTuning.BOUNDARY_CAPTURE_MAX_RADIUS
            );
        }

        if (isSharpCorner)
        {
            return Math.Clamp
            (
                MathF.Max(ExecutionTuning.CORNER_CAPTURE_MIN_RADIUS, frameStep * 1.25f),
                ExecutionTuning.CORNER_CAPTURE_MIN_RADIUS,
                ExecutionTuning.CORNER_CAPTURE_MAX_RADIUS
            );
        }

        return WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;
    }

    private static Vector3 ComputeLookaheadPoint
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeIndex,
        int                           runEnd,
        Vector3                       currentPos,
        float                         lookahead,
        bool                          isAerial
    )
    {
        var (_, segA, rawEnd, _) = steps[activeIndex];
        var segB = isAerial ?
                       rawEnd :
                       ProjectGroundPoint(rawEnd);

        var anchor = ProjectPointOntoSegment(currentPos, segA, segB, isAerial);
        var remain = lookahead;

        var toEnd = Distance(anchor, segB, isAerial);

        if (toEnd       >= remain                       ||
            activeIndex == runEnd                       ||
            IsSharpCorner(steps, activeIndex, isAerial) ||
            (!isAerial && segB.Y - segA.Y > ExecutionTuning.GROUND_STEP_UPWARD_TOLERANCE))
            return InterpolateToward(anchor, segB, remain, toEnd);

        remain -= toEnd;
        var prevEnd = segB;

        for (var i = activeIndex + 1; i <= runEnd; ++i)
        {
            var nextEnd = isAerial ?
                              steps[i].End :
                              ProjectGroundPoint(steps[i].End);
            var segLen = Distance(prevEnd, nextEnd, isAerial);

            if (segLen >= remain ||
                i      == runEnd ||
                IsSharpCorner(steps, i, isAerial))
                return InterpolateToward(prevEnd, nextEnd, remain, segLen);

            remain  -= segLen;
            prevEnd =  nextEnd;
        }

        return prevEnd;
    }

    private static Vector3 ProjectPointOntoSegment
    (
        Vector3 point,
        Vector3 segA,
        Vector3 segB,
        bool    isAerial
    )
    {
        var ab = segB  - segA;
        var ap = point - segA;

        if (!isAerial)
        {
            ab.Y = 0f;
            ap.Y = 0f;
        }

        var lenSq = ab.LengthSquared();

        if (lenSq <= SEGMENT_EPSILON_SQ)
            return segB;

        var t = Math.Clamp(Vector3.Dot(ap, ab) / lenSq, 0f, 1f);
        return Vector3.Lerp(segA, segB, t);
    }

    private static float Distance
    (
        Vector3 a,
        Vector3 b,
        bool    isAerial
    )
    {
        if (isAerial)
            return Vector3.Distance(a, b);

        var dx = b.X                - a.X;
        var dz = b.Z                - a.Z;
        return MathF.Sqrt((dx * dx) + (dz * dz));
    }

    private static Vector3 InterpolateToward
    (
        Vector3 from,
        Vector3 to,
        float   distance,
        float   segmentLength
    )
    {
        if (segmentLength <= SEGMENT_EPSILON_SQ ||
            distance      >= segmentLength)
            return to;

        return Vector3.Lerp(from, to, distance / segmentLength);
    }

    private static Vector3 ProjectGroundPoint
    (
        Vector3 point
    )
    {
        if (GameCollisionService.IsWithinSafeStreamingRadius(point) &&
            GameCollisionService.TrySampleGroundHeight(point, out var groundY))
        {
            return point with
            {
                Y = groundY
            };
        }

        return point;
    }

    #region 常量

    private const float SEGMENT_EPSILON_SQ = 1e-4f;

    private const float LANDING_OVERSHOOT_HANDOFF_RADIUS = 4.0f;

    private static readonly float CornerClampCos = MathF.Cos(ExecutionTuning.CORNER_CLAMP_ANGLE_RAD);

    #endregion
}
