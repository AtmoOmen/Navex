using System.Diagnostics;
using System.Numerics;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Core.Plan;
using Navex.Core.World;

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

    private Vector3 runUpAnchorPos;

    private long phaseTimestamp;

    private long runUpProgressTimestamp;

    private int runUpAttempts;

    private bool allowCloseLaunch;

    public string PhaseName =>
        phase.ToString();

    public int FailCount { get; private set; }

    public void Reset()
    {
        phase                  = JumpExecutionPhase.None;
        runUpAnchorPos         = default;
        phaseTimestamp         = 0;
        runUpProgressTimestamp = 0;
        runUpAttempts          = 0;
        FailCount              = 0;
        allowCloseLaunch       = false;
    }

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl = context.GameControl;

        if (!gameControl.IsFlying() &&
            !gameControl.IsDiving() &&
            gameControl.IsJumping())
        {
            phase = JumpExecutionPhase.Airborne;
            context.DriveTo(step.End, false);
            return StepDriveResult.Continue;
        }

        if (phase == JumpExecutionPhase.Airborne)
        {
            phase = JumpExecutionPhase.None;

            if (currentPos.Y < step.End.Y - StepArrivalEvaluator.JUMP_LAND_MAX_DY_BELOW)
            {
                FailCount++;
                runUpAttempts    = 0;
                allowCloseLaunch = false;

                if (FailCount > MAX_JUMP_FAILURES)
                {
                    Reset();
                    return StepDriveResult.Repath("跳跃未能到达目标高度", true);
                }
            }
        }

        var deltaY  = step.End.Y - currentPos.Y;
        var toEndXZ = new Vector3(step.End.X - currentPos.X, 0f, step.End.Z - currentPos.Z);
        var distXZ  = toEndXZ.Length();

        if (deltaY <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT)
        {
            context.DriveTo(step.End, false);
            TryExecuteFlatJump(step, currentPos);
            return StepDriveResult.Continue;
        }

        var targetSpeed  = gameControl.GetTargetMoveSpeed();
        var currentSpeed = gameControl.GetCurrentMoveSpeed();
        var effectiveSpeed = currentSpeed > 0.5f ?
                                 MathF.Max(currentSpeed, targetSpeed * 0.85f) :
                                 targetSpeed;

        if (!WorldCharacterPhysics.TryComputeJumpTakeoffDistanceWindow(deltaY, effectiveSpeed, out var minDist, out var maxDist))
        {
            Reset();
            return StepDriveResult.Repath("跳跃目标高度超出物理极限", true);
        }

        var linkDirXZ = new Vector3(step.End.X - step.Start.X, 0f, step.End.Z - step.Start.Z);

        if (linkDirXZ.LengthSquared() < 0.01f)
            linkDirXZ = toEndXZ;

        if (linkDirXZ.LengthSquared() < 1e-4f)
        {
            context.DriveTo(step.End, false);
            return StepDriveResult.Continue;
        }

        linkDirXZ = Vector3.Normalize(linkDirXZ);
        var idealDist     = Math.Clamp(minDist     + 0.30f, minDist,                                                  MathF.Max(minDist, maxDist - 0.15f));
        var runUpBackDist = Math.Clamp(idealDist   + 0.50f, minDist                                          + 0.35f, maxDist);
        var runUpTarget   = new Vector3(step.End.X - (linkDirXZ.X * runUpBackDist), currentPos.Y, step.End.Z - (linkDirXZ.Z * runUpBackDist));
        var now           = Stopwatch.GetTimestamp();

        if (phase == JumpExecutionPhase.PrepareRunUp)
        {
            var movedX = currentPos.X - runUpAnchorPos.X;
            var movedZ = currentPos.Z - runUpAnchorPos.Z;

            if ((movedX * movedX) + (movedZ * movedZ) >= 0.10f * 0.10f)
            {
                runUpAnchorPos         = currentPos;
                runUpProgressTimestamp = now;
            }

            var runUpElapsed = Stopwatch.GetElapsedTime(phaseTimestamp,         now).TotalSeconds;
            var stallElapsed = Stopwatch.GetElapsedTime(runUpProgressTimestamp, now).TotalSeconds;

            if (distXZ       >= idealDist                   ||
                runUpElapsed >= JUMP_RUN_UP_TIMEOUT_SECONDS ||
                stallElapsed >= JUMP_RUN_UP_STALL_SECONDS)
            {
                if (distXZ < minDist)
                    allowCloseLaunch = true;

                phase = JumpExecutionPhase.RunAndLaunch;
            }
            else
            {
                context.DriveTo(runUpTarget, false);
                return StepDriveResult.Continue;
            }
        }
        else if (!allowCloseLaunch &&
                 distXZ < minDist)
        {
            if (runUpAttempts < MAX_JUMP_RUN_UP_ATTEMPTS)
            {
                runUpAttempts++;
                phase                  = JumpExecutionPhase.PrepareRunUp;
                phaseTimestamp         = now;
                runUpAnchorPos         = currentPos;
                runUpProgressTimestamp = now;
                context.DriveTo(runUpTarget, false);
                return StepDriveResult.Continue;
            }

            allowCloseLaunch = true;
        }

        phase = JumpExecutionPhase.RunAndLaunch;
        context.DriveTo(step.End, false);

        var canLaunchDistance = allowCloseLaunch ?
                                    distXZ <= maxDist :
                                    distXZ >= minDist &&
                                    distXZ <= maxDist;
        var canLaunchSpeed = allowCloseLaunch ||
                             currentSpeed >= targetSpeed * 0.65f;

        if (canLaunchDistance               &&
            canLaunchSpeed                  &&
            IsAlignedWithDirection(toEndXZ) &&
            context.TryExecuteJump())
        {
            phase            = JumpExecutionPhase.Airborne;
            allowCloseLaunch = false;
        }

        return StepDriveResult.Continue;
    }

    private bool IsAlignedWithDirection
    (
        Vector3 directionXZ
    )
    {
        var player = context.WorldState.LocalPlayer;

        if (player                      == null ||
            directionXZ.LengthSquared() < 1e-4f)
            return true;

        var desired = Angle.FromDirectionXZ(directionXZ);
        var delta   = (desired - player.Rotation.Radians()).Normalized().Rad;
        return MathF.Abs(delta) <= JUMP_ALIGNMENT_MAX_RAD;
    }

    private void TryExecuteFlatJump
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl = context.GameControl;

        if (gameControl.IsFlying() ||
            gameControl.IsDiving() ||
            gameControl.IsJumping())
            return;

        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;

        if ((dxStart * dxStart) + (dzStart * dzStart) > 1.0f * 1.0f)
            return;

        var dxEnd = step.End.X - currentPos.X;
        var dzEnd = step.End.Z - currentPos.Z;

        if ((dxEnd * dxEnd) + (dzEnd * dzEnd) <= 0.75f * 0.75f)
            return;

        if (context.TryExecuteJump())
            phase = JumpExecutionPhase.Airborne;
    }

    #region 常量

    private const float JUMP_RUN_UP_TIMEOUT_SECONDS = 1.2f;

    private const float JUMP_RUN_UP_STALL_SECONDS = 0.35f;

    private const int MAX_JUMP_RUN_UP_ATTEMPTS = 2;

    private const float JUMP_ALIGNMENT_MAX_RAD = 35f * (MathF.PI / 180f);

    private const int MAX_JUMP_FAILURES = 1;

    #endregion
}
