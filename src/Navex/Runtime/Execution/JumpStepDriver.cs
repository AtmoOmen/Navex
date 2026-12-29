using System.Diagnostics;
using System.Numerics;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class JumpStepDriver
(
    StepDriveContext context
)
{
    private enum JumpExecutionPhase
    {
        None,
        PrepareRunUp,
        RunAndLaunch,
        Airborne
    }

    private JumpExecutionPhase phase;

    private long runUpStartTimestamp;

    private bool hasRetriedRunUp;

    public string PhaseName =>
        phase.ToString();

    public int FailCount { get; private set; }

    public void Reset()
    {
        phase               = JumpExecutionPhase.None;
        runUpStartTimestamp = 0;
        hasRetriedRunUp     = false;
        FailCount           = 0;
    }

    public StepDriveResult Drive
    (
        NavigationStep  step,
        NavigationStep? nextStep,
        Vector3         currentPos,
        Vector3         prevPos,
        bool            isFinalStep
    )
    {
        var gameControl = context.GameControl;
        var endPos      = GameCollisionService.ProjectToGround(step.End);

        if (!gameControl.IsFlying() &&
            !gameControl.IsDiving() &&
            gameControl.IsJumping())
        {
            phase = JumpExecutionPhase.Airborne;
            context.DriveTo(endPos, currentPos, false);
            return StepDriveResult.Continue;
        }

        if (!gameControl.IsFlying() &&
            !gameControl.IsDiving() &&
            IsJumpReached(step, endPos, nextStep, currentPos, prevPos, isFinalStep))
        {
            Reset();
            return StepDriveResult.Completed;
        }

        if (phase == JumpExecutionPhase.Airborne)
        {
            phase = JumpExecutionPhase.None;

            if (currentPos.Y < endPos.Y - WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
            {
                FailCount++;

                if (FailCount > ExecutionTuning.MAX_JUMP_FAILURES)
                {
                    Reset();
                    return StepDriveResult.Repath("跳跃未能到达目标高度", true);
                }

                if (!hasRetriedRunUp)
                {
                    hasRetriedRunUp     = true;
                    phase               = JumpExecutionPhase.PrepareRunUp;
                    runUpStartTimestamp = Stopwatch.GetTimestamp();
                }
            }
        }

        var deltaY = endPos.Y - currentPos.Y;

        if (deltaY <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
        {
            context.DriveTo(endPos, currentPos, false);
            TryExecuteFlatJump(step.Start, endPos, currentPos);
            return StepDriveResult.Continue;
        }

        var targetSpeed = gameControl.GetTargetMoveSpeed();

        if (!WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow(deltaY, targetSpeed, out var minDist, out var maxDist))
        {
            Reset();
            return StepDriveResult.Repath("跳跃目标高度超出物理极限", true);
        }

        var distXZ = StepArrivalMatcher.DistanceXZ(currentPos, endPos);

        if (phase == JumpExecutionPhase.PrepareRunUp)
        {
            var runUpElapsed = Stopwatch.GetElapsedTime(runUpStartTimestamp).TotalSeconds;

            if (runUpElapsed < ExecutionTuning.JUMP_RUN_UP_TIMEOUT_SECONDS                                                           &&
                TryComputeRetryRunUpTarget(step.Start, endPos, currentPos, minDist, maxDist, out var runUpTarget, out var retryDist) &&
                distXZ < retryDist)
            {
                context.DriveTo(runUpTarget, currentPos, false);
                return StepDriveResult.Continue;
            }

            phase = JumpExecutionPhase.RunAndLaunch;
        }

        phase = JumpExecutionPhase.RunAndLaunch;
        context.DriveTo(endPos, currentPos, false);

        if (distXZ > maxDist ||
            !context.TryExecuteJump())
            return StepDriveResult.Continue;

        phase = JumpExecutionPhase.Airborne;
        return StepDriveResult.Continue;
    }

    private static bool TryComputeRetryRunUpTarget
    (
        Vector3     startPos,
        Vector3     endPos,
        Vector3     currentPos,
        float       minDist,
        float       maxDist,
        out Vector3 runUpTarget,
        out float   retryDist
    )
    {
        runUpTarget = default;
        retryDist   = MathF.Min(MathF.Max(minDist, maxDist * 0.70f), 2.0f);

        var linkDirXZ = new Vector3(endPos.X - startPos.X, 0f, endPos.Z - startPos.Z);

        if (linkDirXZ.LengthSquared() < DIRECTION_EPSILON_SQ)
            linkDirXZ = new(endPos.X - currentPos.X, 0f, endPos.Z - currentPos.Z);

        if (linkDirXZ.LengthSquared() < DIRECTION_EPSILON_SQ)
            return false;

        linkDirXZ   = Vector3.Normalize(linkDirXZ);
        runUpTarget = new(endPos.X - (linkDirXZ.X * retryDist), currentPos.Y, endPos.Z - (linkDirXZ.Z * retryDist));
        return true;
    }

    private void TryExecuteFlatJump
    (
        Vector3 startPos,
        Vector3 endPos,
        Vector3 currentPos
    )
    {
        const float START_RADIUS = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

        if (StepArrivalMatcher.DistanceXZSquared(startPos, currentPos) > START_RADIUS * START_RADIUS)
            return;

        if (StepArrivalMatcher.DistanceXZSquared
                (endPos, currentPos) <=
            WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS)
            return;

        if (context.TryExecuteJump())
            phase = JumpExecutionPhase.Airborne;
    }

    private static bool IsJumpReached
    (
        NavigationStep  step,
        Vector3         endPos,
        NavigationStep? nextStep,
        Vector3         currentPos,
        Vector3         prevPos,
        bool            isFinalStep
    ) =>
        StepArrivalMatcher.IsReachedGround
        (
            step,
            endPos,
            nextStep,
            currentPos,
            prevPos,
            isFinalStep ?
                StepArrivalMatcher.CaptureKind.FinalDestination :
                StepArrivalMatcher.CaptureKind.Normal,
            WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
            WorldCharacterPhysics.CHARACTER_HEIGHT,
            true
        );

    #region 常量

    private const float DIRECTION_EPSILON_SQ = 1e-4f;

    #endregion
}
