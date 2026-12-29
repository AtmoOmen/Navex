using System.Diagnostics;
using System.Numerics;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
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

    private bool allowCloseLaunch;

    public string PhaseName =>
        phase.ToString();

    public int FailCount { get; private set; }

    public void Reset()
    {
        phase               = JumpExecutionPhase.None;
        runUpStartTimestamp = 0;
        allowCloseLaunch    = false;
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
        var endPos      = SampleGroundPoint(step.End);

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
            IsJumpReached(step.Start, endPos, nextStep, currentPos, prevPos, isFinalStep))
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
                allowCloseLaunch = false;

                if (FailCount > ExecutionTuning.MAX_JUMP_FAILURES)
                {
                    Reset();
                    return StepDriveResult.Repath("跳跃未能到达目标高度", true);
                }
            }
        }

        var deltaY  = endPos.Y - currentPos.Y;
        var toEndXZ = new Vector3(endPos.X - currentPos.X, 0f, endPos.Z - currentPos.Z);
        var distXZ  = toEndXZ.Length();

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

        var linkDirXZ = new Vector3(endPos.X - step.Start.X, 0f, endPos.Z - step.Start.Z);

        if (linkDirXZ.LengthSquared() < DIRECTION_EPSILON_SQ)
            linkDirXZ = toEndXZ;

        if (linkDirXZ.LengthSquared() < DIRECTION_EPSILON_SQ)
        {
            context.DriveTo(endPos, currentPos, false);
            return StepDriveResult.Continue;
        }

        linkDirXZ = Vector3.Normalize(linkDirXZ);
        var windowSpan    = maxDist - minDist;
        var launchMinDist = minDist + (windowSpan * LAUNCH_MIN_WINDOW_RATIO);
        var idealDist     = minDist + (windowSpan * IDEAL_RUNUP_WINDOW_RATIO);
        var runUpTarget   = new Vector3(endPos.X - (linkDirXZ.X * maxDist), currentPos.Y, endPos.Z - (linkDirXZ.Z * maxDist));
        var now           = Stopwatch.GetTimestamp();

        if (phase == JumpExecutionPhase.PrepareRunUp)
        {
            var runUpElapsed = Stopwatch.GetElapsedTime(runUpStartTimestamp, now).TotalSeconds;

            if (distXZ       >= idealDist ||
                runUpElapsed >= ExecutionTuning.JUMP_RUN_UP_TIMEOUT_SECONDS)
            {
                if (distXZ < launchMinDist)
                    allowCloseLaunch = true;

                phase = JumpExecutionPhase.RunAndLaunch;
            }
            else
            {
                context.DriveTo(runUpTarget, currentPos, false);
                return StepDriveResult.Continue;
            }
        }
        else if (!allowCloseLaunch &&
                 distXZ < launchMinDist)
        {
            phase               = JumpExecutionPhase.PrepareRunUp;
            runUpStartTimestamp = now;
            context.DriveTo(runUpTarget, currentPos, false);
            return StepDriveResult.Continue;
        }

        phase = JumpExecutionPhase.RunAndLaunch;
        context.DriveTo(endPos, currentPos, false);

        var canLaunchDistance = allowCloseLaunch ?
                                    distXZ <= maxDist :
                                    distXZ >= launchMinDist &&
                                    distXZ <= maxDist;

        if (!canLaunchDistance               ||
            !IsAlignedWithDirection(toEndXZ) ||
            !context.TryExecuteJump())
            return StepDriveResult.Continue;

        phase            = JumpExecutionPhase.Airborne;
        allowCloseLaunch = false;

        return StepDriveResult.Continue;
    }

    private bool IsAlignedWithDirection
    (
        Vector3 directionXZ
    )
    {
        var player = context.WorldState.LocalPlayer;

        if (player                      == null ||
            directionXZ.LengthSquared() < DIRECTION_EPSILON_SQ)
            return true;

        var desired = Angle.FromDirectionXZ(directionXZ);
        var delta   = (desired - player.Rotation.Radians()).Normalized().Rad;
        return MathF.Abs(delta) <= ExecutionTuning.JUMP_ALIGNMENT_MAX_RAD;
    }

    private void TryExecuteFlatJump
    (
        Vector3 startPos,
        Vector3 endPos,
        Vector3 currentPos
    )
    {
        var         dxStart = startPos.X - currentPos.X;
        var         dzStart = startPos.Z - currentPos.Z;
        const float START_R = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f;

        if ((dxStart * dxStart) + (dzStart * dzStart) > START_R * START_R)
            return;

        var         dxEnd = endPos.X - currentPos.X;
        var         dzEnd = endPos.Z - currentPos.Z;
        const float END_R = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;

        if ((dxEnd * dxEnd) + (dzEnd * dzEnd) <= END_R * END_R)
            return;

        if (context.TryExecuteJump())
            phase = JumpExecutionPhase.Airborne;
    }

    private static bool IsJumpReached
    (
        Vector3         startPos,
        Vector3         endPos,
        NavigationStep? nextStep,
        Vector3         currentPos,
        Vector3         prevPos,
        bool            isFinalStep
    )
    {
        if (currentPos.Y < endPos.Y - WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
            return false;

        if (MathF.Abs(currentPos.Y - endPos.Y) > WorldCharacterPhysics.CHARACTER_HEIGHT)
            return false;

        var radius = isFinalStep ?
                         ExecutionTuning.FINAL_STOP_RADIUS :
                         WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;
        var dx = endPos.X - currentPos.X;
        var dz = endPos.Z - currentPos.Z;

        if ((dx * dx) + (dz * dz) <= radius * radius)
            return true;

        var flatEnd = endPos with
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

        if (isFinalStep)
            return false;

        var flatStart = startPos with
        {
            Y = 0f
        };
        var segDir = flatEnd - flatStart;

        if (segDir.LengthSquared()                                                      > DIRECTION_EPSILON_SQ &&
            Vector3.Dot(flatCurr - flatEnd, segDir)                                     >= 0f                  &&
            WaypointProgressionMath.DistanceToLineSegment(flatCurr, flatStart, flatEnd) <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * 2f)
            return true;

        return nextStep is { } next &&
               ContinuousPathFollower.IsLandingHandoffToNextStep(flatEnd, segDir, next.Start, next.End, flatCurr);
    }

    private static Vector3 SampleGroundPoint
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

    private const float DIRECTION_EPSILON_SQ = 1e-4f;

    private const float LAUNCH_MIN_WINDOW_RATIO = 0.30f;

    private const float IDEAL_RUNUP_WINDOW_RATIO = 0.70f;

    #endregion
}
