using System.Diagnostics;
using System.Numerics;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class GroundObstructionResolver
{
    public readonly record struct Resolution
    (
        Vector3 SteeringDirection,
        bool    ShouldJump
    );

    private long lastSampleTimestamp;

    private long snagWindowStartTimestamp;

    private float windowExpectedForward;

    private float windowActualForward;

    private long lastJumpTimestamp;

    private Vector3 activeDeflectDir;

    private long deflectUntilTimestamp;

    public void Reset()
    {
        lastSampleTimestamp      = 0;
        snagWindowStartTimestamp = 0;
        windowExpectedForward    = 0f;
        windowActualForward      = 0f;
        activeDeflectDir         = Vector3.Zero;
        deflectUntilTimestamp    = 0;
    }

    public Resolution Resolve
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       prevPos,
        Vector3                       desiredDirection,
        GameControlService            gameControl
    )
    {
        var flatDesired = desiredDirection with
        {
            Y = 0f
        };
        var lenSq = flatDesired.LengthSquared();

        if (lenSq <= DIRECTION_EPSILON_SQ)
        {
            Reset();
            return new(desiredDirection, false);
        }

        var unitDir = flatDesired / MathF.Sqrt(lenSq);
        var now     = Stopwatch.GetTimestamp();
        var dt = lastSampleTimestamp > 0 ?
                     Math.Clamp((float)Stopwatch.GetElapsedTime(lastSampleTimestamp, now).TotalSeconds, MIN_DT, MAX_DT) :
                     DEFAULT_DT;
        lastSampleTimestamp = now;

        if (gameControl.IsJumping() ||
            gameControl.IsFlying()  ||
            gameControl.IsDiving()  ||
            !GameCollisionService.IsWithinSafeStreamingRadius(currentPos))
        {
            ResetSnagWindow();
            return new(unitDir, false);
        }

        var currentSpeed    = gameControl.GetCurrentMoveSpeed();
        var expectedForward = currentSpeed * dt;
        var actualForward   = ((currentPos.X - prevPos.X) * unitDir.X) + ((currentPos.Z - prevPos.Z) * unitDir.Z);
        var isSnagged       = UpdateSnagWindow(currentSpeed, expectedForward, actualForward, now);

        var right     = new Vector3(-unitDir.Z, 0f, unitDir.X);
        var probeDist = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS + Math.Clamp(currentSpeed * PROBE_LOOKAHEAD_TIME, MIN_EXTRA_PROBE_DIST, MAX_EXTRA_PROBE_DIST);

        if (isSnagged)
            return ResolveSnagged(steps, activeStepIndex, currentPos, unitDir, right, probeDist, now, gameControl);

        var isAscendingStep = steps[activeStepIndex].End.Y - currentPos.Y > ASCENDING_STEP_THRESHOLD;

        return isAscendingStep ?
                   new(unitDir, false) :
                   ResolveProactiveShoulderClearance(currentPos, unitDir, right, probeDist, now);
    }

    private Resolution ResolveProactiveShoulderClearance
    (
        Vector3 currentPos,
        Vector3 unitDir,
        Vector3 right,
        float   probeDist,
        long    now
    )
    {
        var midY         = currentPos.Y + WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y;
        var shoulderDist = probeDist * SHOULDER_PROBE_RATIO;
        var leftOrigin   = new Vector3(currentPos.X - (right.X * SIDE_RAY_OFFSET), midY, currentPos.Z - (right.Z * SIDE_RAY_OFFSET));
        var rightOrigin  = new Vector3(currentPos.X + (right.X * SIDE_RAY_OFFSET), midY, currentPos.Z + (right.Z * SIDE_RAY_OFFSET));
        var leftBlocked  = GameCollisionService.TryRaycastObstacle(leftOrigin,  unitDir, shoulderDist, out _);
        var rightBlocked = GameCollisionService.TryRaycastObstacle(rightOrigin, unitDir, shoulderDist, out _);

        if (leftBlocked != rightBlocked)
        {
            var clearSign = leftBlocked ?
                                1f :
                                -1f;
            var deflected = Vector3.Normalize(unitDir + (right * (clearSign * SHOULDER_DEFLECT_WEIGHT)));
            activeDeflectDir      = deflected;
            deflectUntilTimestamp = now + (long)(ExecutionTuning.WALL_SLIDE_HOLD_SECONDS * Stopwatch.Frequency);
            return new(deflected, false);
        }

        if (now                              < deflectUntilTimestamp &&
            activeDeflectDir.LengthSquared() > DIRECTION_EPSILON_SQ)
            return new(activeDeflectDir, false);

        return new(unitDir, false);
    }

    private Resolution ResolveSnagged
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       unitDir,
        Vector3                       right,
        float                         probeDist,
        long                          now,
        GameControlService            gameControl
    )
    {
        var lowY   = currentPos.Y + LOW_OBSTACLE_PROBE_Y;
        var midY   = currentPos.Y + WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y;
        var clearY = currentPos.Y + JUMP_CLEARANCE_PROBE_Y;

        var hasLowHit   = TryProbeTripleRay(currentPos, unitDir, right, lowY,   probeDist, out var lowHit);
        var hasMidHit   = TryProbeTripleRay(currentPos, unitDir, right, midY,   probeDist, out var midHit);
        var hasClearHit = TryProbeTripleRay(currentPos, unitDir, right, clearY, probeDist, out _);

        var jumpCooldownElapsed = lastJumpTimestamp                                             == 0 ||
                                  Stopwatch.GetElapsedTime(lastJumpTimestamp, now).TotalSeconds >= ExecutionTuning.OBSTACLE_JUMP_COOLDOWN_SECONDS;

        if ((hasLowHit || hasMidHit) &&
            !hasClearHit             &&
            jumpCooldownElapsed      &&
            gameControl.CanJump()    &&
            HasJumpHeadroom(currentPos))
        {
            ResetSnagWindow();
            lastJumpTimestamp = now;
            return new(unitDir, true);
        }

        if (!hasMidHit &&
            !hasLowHit)
            return new(unitDir, false);

        var wallHit = hasMidHit ?
                          midHit :
                          lowHit;
        var slideDir = ComputeWallSlideDirection(steps, activeStepIndex, currentPos, unitDir, right, wallHit.Normal);
        activeDeflectDir      = slideDir;
        deflectUntilTimestamp = now + (long)(ExecutionTuning.WALL_SLIDE_HOLD_SECONDS * Stopwatch.Frequency);
        return new(slideDir, false);
    }

    private bool UpdateSnagWindow
    (
        float currentSpeed,
        float expectedForward,
        float actualForward,
        long  now
    )
    {
        if (currentSpeed < MIN_SNAG_CHECK_SPEED)
        {
            ResetSnagWindow();
            return false;
        }

        if (snagWindowStartTimestamp == 0)
            snagWindowStartTimestamp = now;

        windowExpectedForward += expectedForward;
        windowActualForward   += MathF.Max(0f, actualForward);

        if (Stopwatch.GetElapsedTime(snagWindowStartTimestamp, now).TotalSeconds < ExecutionTuning.SNAG_TRIGGER_SECONDS)
            return false;

        if (windowExpectedForward >= MIN_WINDOW_EVAL_DIST &&
            windowActualForward   < windowExpectedForward * SNAG_PROGRESS_RATIO)
            return true;

        snagWindowStartTimestamp = now;
        windowExpectedForward    = 0f;
        windowActualForward      = 0f;
        return false;
    }

    private void ResetSnagWindow()
    {
        snagWindowStartTimestamp = 0;
        windowExpectedForward    = 0f;
        windowActualForward      = 0f;
    }

    private static bool TryProbeTripleRay
    (
        Vector3                               currentPos,
        Vector3                               unitDir,
        Vector3                               right,
        float                                 heightY,
        float                                 distance,
        out GameCollisionService.CollisionHit closestHit
    )
    {
        closestHit = default;
        var found = false;

        var centerOrigin = currentPos with
        {
            Y = heightY
        };
        var leftOrigin  = new Vector3(currentPos.X - (right.X * SIDE_RAY_OFFSET), heightY, currentPos.Z - (right.Z * SIDE_RAY_OFFSET));
        var rightOrigin = new Vector3(currentPos.X + (right.X * SIDE_RAY_OFFSET), heightY, currentPos.Z + (right.Z * SIDE_RAY_OFFSET));

        if (GameCollisionService.TryRaycastObstacle(centerOrigin, unitDir, distance, out var centerHit))
        {
            closestHit = centerHit;
            found      = true;
        }

        if (GameCollisionService.TryRaycastObstacle(leftOrigin, unitDir, distance, out var leftHit) &&
            (!found || leftHit.Distance < closestHit.Distance))
        {
            closestHit = leftHit;
            found      = true;
        }

        if (!GameCollisionService.TryRaycastObstacle(rightOrigin, unitDir, distance, out var rightHit) ||
            (found && rightHit.Distance >= closestHit.Distance))
            return found;

        closestHit = rightHit;
        return true;
    }

    private static bool HasJumpHeadroom
    (
        Vector3 currentPos
    )
    {
        var origin = currentPos with
        {
            Y = currentPos.Y + WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y
        };
        const float DISTANCE = WorldCharacterPhysics.JUMP_HEIGHT + WorldCharacterPhysics.COLLISION_SPHERE_RADIUS - WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y;
        return !GameCollisionService.TryRaycastObstacle(origin, Vector3.UnitY, DISTANCE, out _);
    }

    private static Vector3 ComputeWallSlideDirection
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       unitDir,
        Vector3                       right,
        Vector3                       hitNormal
    )
    {
        var normalXZ = hitNormal with
        {
            Y = 0f
        };
        var normSq = normalXZ.LengthSquared();

        if (normSq <= DIRECTION_EPSILON_SQ)
            return unitDir;

        normalXZ /= MathF.Sqrt(normSq);

        var tangent = unitDir - (normalXZ * Vector3.Dot(unitDir, normalXZ));

        if (tangent.LengthSquared() <= TANGENT_EPSILON_SQ)
        {
            var leftTangent  = new Vector3(-normalXZ.Z, 0f, normalXZ.X);
            var rightTangent = -leftTangent;

            var biasTarget = ResolveFallbackBiasDirection(steps, activeStepIndex, currentPos, right);
            tangent = Vector3.Dot(leftTangent, biasTarget) >= Vector3.Dot(rightTangent, biasTarget) ?
                          leftTangent :
                          rightTangent;
        }
        else
            tangent = Vector3.Normalize(tangent);

        var blended = tangent + (normalXZ * WALL_PUSH_WEIGHT);
        return blended.LengthSquared() > DIRECTION_EPSILON_SQ ?
                   Vector3.Normalize(blended) :
                   tangent;
    }

    private static Vector3 ResolveFallbackBiasDirection
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       fallbackRight
    )
    {
        var nextIndex = Math.Min(activeStepIndex + 1, steps.Count - 1);
        var toNext = (steps[nextIndex].End - currentPos) with
        {
            Y = 0f
        };
        return toNext.LengthSquared() > DIRECTION_EPSILON_SQ ?
                   Vector3.Normalize(toNext) :
                   fallbackRight;
    }

    #region 常量

    private const float DIRECTION_EPSILON_SQ = 1e-4f;

    private const float TANGENT_EPSILON_SQ = 1e-2f;

    private const float MIN_DT = 1e-3f;

    private const float MAX_DT = 0.25f;

    private const float DEFAULT_DT = 1f / 60f;

    private const float MIN_SNAG_CHECK_SPEED = 1.5f;

    private const float SNAG_PROGRESS_RATIO = 0.25f;

    private const float MIN_WINDOW_EVAL_DIST = 0.20f;

    private const float PROBE_LOOKAHEAD_TIME = 0.08f;

    private const float MIN_EXTRA_PROBE_DIST = 0.35f;

    private const float MAX_EXTRA_PROBE_DIST = 0.75f;

    private const float SHOULDER_PROBE_RATIO = 0.75f;

    private const float SHOULDER_DEFLECT_WEIGHT = 0.45f;

    private const float SIDE_RAY_OFFSET = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 0.7f;

    private const float LOW_OBSTACLE_PROBE_Y = 0.35f;

    private const float JUMP_CLEARANCE_PROBE_Y = WorldCharacterPhysics.JUMP_HEIGHT - 0.15f;

    private const float ASCENDING_STEP_THRESHOLD = 0.25f;

    private const float WALL_PUSH_WEIGHT = 0.25f;

    #endregion
}
