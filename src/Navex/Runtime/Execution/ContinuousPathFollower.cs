using System.Numerics;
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
            var captureKind = ClassifyCaptureKind(steps, index, runEnd, isAerial);
            NavigationStep? nextStep = index < runEnd ?
                                           steps[index + 1] :
                                           null;

            if (!IsStepReached(steps[index], nextStep, gameControl, currentPos, prevPos, isAerial, captureKind))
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

    private static StepArrivalMatcher.CaptureKind ClassifyCaptureKind
    (
        IReadOnlyList<NavigationStep> steps,
        int                           index,
        int                           runEnd,
        bool                          isAerial
    )
    {
        if (index == steps.Count - 1)
            return StepArrivalMatcher.CaptureKind.FinalDestination;

        if (index == runEnd)
        {
            return steps[index + 1].Action == NavigationActionKind.Jump ?
                       StepArrivalMatcher.CaptureKind.JumpHandoff :
                       StepArrivalMatcher.CaptureKind.RunBoundary;
        }

        return IsSharpCorner(steps, index, isAerial) ?
                   StepArrivalMatcher.CaptureKind.SharpCorner :
                   StepArrivalMatcher.CaptureKind.Normal;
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
        NavigationStep                 step,
        NavigationStep?                nextStep,
        GameControlService             gameControl,
        Vector3                        currentPos,
        Vector3                        prevPos,
        bool                           isAerial,
        StepArrivalMatcher.CaptureKind captureKind
    )
    {
        var isFinal = captureKind == StepArrivalMatcher.CaptureKind.FinalDestination;

        if (isAerial)
        {
            return step.Action switch
            {
                NavigationActionKind.Fly when !gameControl.IsFlying()      && !isFinal => false,
                NavigationActionKind.DiveMove when !gameControl.IsDiving() && !isFinal => false,
                _                                                                      => StepArrivalMatcher.IsReached3D(step, currentPos, prevPos, captureKind)
            };
        }

        if (isFinal &&
            gameControl.IsFlying())
            return false;

        if (step.Action == NavigationActionKind.Drop &&
            gameControl.IsJumping())
            return false;

        var targetPos = GameCollisionService.ProjectToGround(step.End);
        return StepArrivalMatcher.IsReachedGround
        (
            step,
            targetPos,
            nextStep,
            currentPos,
            prevPos,
            captureKind,
            ExecutionTuning.GROUND_STEP_UPWARD_TOLERANCE,
            WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
            step.Action == NavigationActionKind.Drop
        );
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
                       GameCollisionService.ProjectToGround(rawEnd);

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
                              GameCollisionService.ProjectToGround(steps[i].End);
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
    ) =>
        isAerial ?
            Vector3.Distance(a, b) :
            StepArrivalMatcher.DistanceXZ(a, b);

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

    #region 常量

    private const float SEGMENT_EPSILON_SQ = 1e-4f;

    private static readonly float CornerClampCos = MathF.Cos(ExecutionTuning.CORNER_CLAMP_ANGLE_RAD);

    #endregion
}
