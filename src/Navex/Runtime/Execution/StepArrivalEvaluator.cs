using System.Numerics;
using Navex.Core.Geometry;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal static class StepArrivalEvaluator
{
    public static bool IsStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        NavigationStep?    nextStep,
        Vector3            currentPos,
        Vector3            prevPos,
        bool               isFinalStep
    )
    {
        var precision = ResolveStepPrecision(step, isFinalStep);

        return step.Action switch
        {
            NavigationActionKind.Fly         => IsFlightStepReached(gameControl, step, currentPos, prevPos, precision, isFinalStep),
            NavigationActionKind.Takeoff     => IsTakeoffStepReached(gameControl, step, currentPos, precision),
            NavigationActionKind.Land        => IsLandStepReached(gameControl, step, currentPos, prevPos, precision),
            NavigationActionKind.DiveMove    => IsDiveMoveStepReached(gameControl, step, currentPos, prevPos, precision, isFinalStep),
            NavigationActionKind.EnterDive   => gameControl.IsDiving(),
            NavigationActionKind.ExitDive    => !gameControl.IsDiving(),
            NavigationActionKind.Jump        => IsJumpStepReached(gameControl, step, currentPos, prevPos, precision, isFinalStep),
            NavigationActionKind.Teleport    => IsTransferStepReached(step, currentPos),
            NavigationActionKind.ClientPath  => IsTransferStepReached(step, currentPos),
            NavigationActionKind.GimmickJump => IsTransferStepReached(step, currentPos),
            _                                => IsGroundStepReached(gameControl, step, nextStep, currentPos, prevPos, precision, isFinalStep)
        };
    }

    public static bool CanWalkToLandTarget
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

    public static bool HasPostTransferDomainMismatch
    (
        GameControlService gameControl,
        NavigationStep     nextStep
    ) =>
        gameControl.IsDiving() ?
            nextStep.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff or NavigationActionKind.Land or NavigationActionKind.Walk
                or NavigationActionKind.Jump :
            nextStep.Action is NavigationActionKind.DiveMove or NavigationActionKind.ExitDive;

    private static float ResolveStepPrecision
    (
        NavigationStep step,
        bool           isFinalStep
    )
    {
        if (isFinalStep)
            return FINAL_STOP_PRECISION;

        return step.Action is NavigationActionKind.Fly or NavigationActionKind.DiveMove ?
                   INTERMEDIATE_FLIGHT_PRECISION :
                   INTERMEDIATE_GROUND_PRECISION;
    }

    private static bool IsFlightStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        Vector3            currentPos,
        Vector3            prevPos,
        float              tolerance,
        bool               isFinalStep
    )
    {
        if (!gameControl.IsFlying() &&
            !isFinalStep)
            return false;

        return Is3DStepReached(step, currentPos, prevPos, tolerance, isFinalStep);
    }

    private static bool IsDiveMoveStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        Vector3            currentPos,
        Vector3            prevPos,
        float              tolerance,
        bool               isFinalStep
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

    private static bool IsTakeoffStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        Vector3            currentPos,
        float              precision
    )
    {
        if (!gameControl.IsFlying())
            return false;

        var radius = MathF.Max(TAKEOFF_ARRIVAL_RADIUS, precision);

        if (Vector3.DistanceSquared(currentPos, step.End) <= radius * radius)
            return true;

        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        return currentPos.Y >= step.End.Y - 0.5f &&
               (dx * dx)                  + (dz * dz) <= 1.5f * 1.5f;
    }

    private static bool IsLandStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        Vector3            currentPos,
        Vector3            prevPos,
        float              precision
    )
    {
        if (gameControl.IsFlying())
            return false;

        var landPrecision = MathF.Max(precision, LAND_GROUND_ARRIVAL_RADIUS);
        return IsHorizontalReached(currentPos, prevPos, step.End, landPrecision, LAND_GROUND_ARRIVAL_MAX_DY);
    }

    private static bool IsTransferStepReached
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        var dy = MathF.Abs(step.End.Y - currentPos.Y);

        if ((dx * dx) + (dz * dz) > TRANSFER_ARRIVAL_RADIUS * TRANSFER_ARRIVAL_RADIUS ||
            dy                    > 4.5f)
            return false;

        return Vector3.DistanceSquared(currentPos, step.Start) >= Vector3.DistanceSquared(currentPos, step.End) ||
               Vector3.DistanceSquared(step.Start, step.End)   <= 4f * 4f;
    }

    private static bool IsJumpStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        Vector3            currentPos,
        Vector3            prevPos,
        float              precision,
        bool               isFinalStep
    )
    {
        if (gameControl.IsFlying() ||
            gameControl.IsDiving() ||
            gameControl.IsJumping())
            return false;

        if (currentPos.Y < step.End.Y - JUMP_LAND_MAX_DY_BELOW)
            return false;

        var landPrecision = MathF.Max(precision, JUMP_LAND_ARRIVAL_RADIUS);

        if (IsHorizontalReached(currentPos, prevPos, step.End, landPrecision, 1.0f))
            return true;

        return !isFinalStep &&
               HasPassedFlatSegment(step, currentPos);
    }

    private static bool IsGroundStepReached
    (
        GameControlService gameControl,
        NavigationStep     step,
        NavigationStep?    nextStep,
        Vector3            currentPos,
        Vector3            prevPos,
        float              precision,
        bool               isFinalStep
    )
    {
        if (isFinalStep &&
            gameControl.IsFlying())
            return false;

        var requiresPrecise = RequiresPreciseGroundArrival(step, nextStep);
        var effectivePrecision = !isFinalStep && requiresPrecise ?
                                     GROUND_PRECISE_PRECISION :
                                     precision;
        var maxDyBelow = requiresPrecise ?
                             GROUND_PRECISE_MAX_DY_BELOW :
                             GROUND_DEFAULT_MAX_DY;
        var maxDyAbove = requiresPrecise ?
                             GROUND_PRECISE_MAX_DY_ABOVE :
                             GROUND_DEFAULT_MAX_DY;

        if (IsHorizontalReached(currentPos, prevPos, step.End, effectivePrecision, maxDyBelow, maxDyAbove))
            return true;

        if (isFinalStep ||
            requiresPrecise)
            return false;

        var dy = MathF.Abs(step.End.Y - currentPos.Y);

        return dy <= GROUND_PASS_MAX_DY &&
               HasPassedFlatSegment(step, currentPos);
    }

    private static bool RequiresPreciseGroundArrival
    (
        NavigationStep  step,
        NavigationStep? nextStep
    )
    {
        if (nextStep is not { } next)
            return true;

        if (next.Action.RequiresPreciseGroundArrival)
            return true;

        if (MathF.Abs(step.End.Y - step.Start.Y) > GROUND_SLOPE_DY_THRESHOLD ||
            MathF.Abs(next.End.Y - next.Start.Y) > GROUND_SLOPE_DY_THRESHOLD)
            return true;

        var curDir = new Vector2(step.End.X - step.Start.X, step.End.Z - step.Start.Z);
        var nxtDir = new Vector2(next.End.X - next.Start.X, next.End.Z - next.Start.Z);

        if (curDir.LengthSquared() <= 1e-4f ||
            nxtDir.LengthSquared() <= 1e-4f)
            return true;

        var cosAngle = Vector2.Dot(Vector2.Normalize(curDir), Vector2.Normalize(nxtDir));
        return cosAngle < SHARP_TURN_COS_THRESHOLD;
    }

    private static bool HasPassedFlatSegment
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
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
               WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= GROUND_PASS_MAX_LATERAL;
    }

    private static bool IsHorizontalReached
    (
        Vector3 current,
        Vector3 previous,
        Vector3 target,
        float   tolerance,
        float   maxDy
    ) =>
        IsHorizontalReached(current, previous, target, tolerance, maxDy, maxDy);

    private static bool IsHorizontalReached
    (
        Vector3 current,
        Vector3 previous,
        Vector3 target,
        float   tolerance,
        float   maxDyBelow,
        float   maxDyAbove
    )
    {
        var signedDy = current.Y - target.Y;

        if (signedDy < -maxDyBelow ||
            signedDy > maxDyAbove)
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

    #region 常量

    public const float FINAL_STOP_PRECISION = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.1f;

    private const float INTERMEDIATE_GROUND_PRECISION = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.5f;

    private const float INTERMEDIATE_FLIGHT_PRECISION = WorldCharacterPhysics.FLIGHT_CAPSULE_RADIUS;

    internal const float JUMP_LAND_MAX_DY_BELOW = WorldCharacterPhysics.FLIGHT_MIN_AIR_CLEARANCE;

    private const float TAKEOFF_ARRIVAL_RADIUS = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

    private const float LAND_GROUND_ARRIVAL_RADIUS = WorldCharacterPhysics.FLIGHT_MIN_AIR_CLEARANCE;

    private const float LAND_GROUND_ARRIVAL_MAX_DY = WorldCharacterPhysics.CHARACTER_HEIGHT;

    private const float JUMP_LAND_ARRIVAL_RADIUS = WorldCharacterPhysics.FLIGHT_MIN_AIR_CLEARANCE;

    private const float TRANSFER_ARRIVAL_RADIUS = 3.0f;

    private const float LAND_GROUND_WALK_MAX_DIST_SQ = 6f * 6f;

    private const float LAND_GROUND_WALK_MAX_DY = 2.5f;

    private const float GROUND_DEFAULT_MAX_DY = WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 1.75f;

    private const float GROUND_PRECISE_PRECISION = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.24f;

    private const float GROUND_PRECISE_MAX_DY_BELOW = WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 0.35f;

    private const float GROUND_PRECISE_MAX_DY_ABOVE = WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 0.9f;

    private const float GROUND_PASS_MAX_DY = WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 1.2f;

    private const float GROUND_PASS_MAX_LATERAL = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.9f;

    private const float GROUND_SLOPE_DY_THRESHOLD = 0.20f;

    private const float SHARP_TURN_COS_THRESHOLD = 0.85f;

    #endregion
}
