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
    GameWorldState     worldState,
    GameControlService gameControl,
    MovementInputHook  movement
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

    private long nextJumpAllowedTimestamp;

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
        if (!gameControl.IsFlying() &&
            !gameControl.IsDiving() &&
            gameControl.IsJumping())
        {
            phase = JumpExecutionPhase.Airborne;
            DriveGroundTo(step.End);
            return StepDriveResult.Continue;
        }

        if (phase == JumpExecutionPhase.Airborne)
        {
            phase = JumpExecutionPhase.None;

            if (currentPos.Y < step.End.Y - JUMP_LAND_MAX_DY_BELOW)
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
            DriveGroundTo(step.End);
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
            DriveGroundTo(step.End);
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
                DriveGroundTo(runUpTarget);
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
                DriveGroundTo(runUpTarget);
                return StepDriveResult.Continue;
            }

            allowCloseLaunch = true;
        }

        phase = JumpExecutionPhase.RunAndLaunch;
        DriveGroundTo(step.End);

        var canLaunchDistance = allowCloseLaunch ?
                                    distXZ <= maxDist :
                                    distXZ >= minDist &&
                                    distXZ <= maxDist;
        var canLaunchSpeed = allowCloseLaunch ||
                             currentSpeed >= targetSpeed * 0.65f;

        if (canLaunchDistance               &&
            canLaunchSpeed                  &&
            IsAlignedWithDirection(toEndXZ) &&
            now >= nextJumpAllowedTimestamp &&
            gameControl.CanJump())
        {
            gameControl.ExecuteJump();
            nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
            phase                    = JumpExecutionPhase.Airborne;
            allowCloseLaunch         = false;
        }

        return StepDriveResult.Continue;
    }

    private void DriveGroundTo
    (
        Vector3 target
    )
    {
        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = false;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
    }

    private bool IsAlignedWithDirection
    (
        Vector3 directionXZ
    )
    {
        var player = worldState.LocalPlayer;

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

        var now = Stopwatch.GetTimestamp();

        if (now < nextJumpAllowedTimestamp ||
            !gameControl.CanJump())
            return;

        gameControl.ExecuteJump();
        nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
        phase                    = JumpExecutionPhase.Airborne;
    }

    #region 常量

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    private const float JUMP_LAND_MAX_DY_BELOW = 0.35f;

    private const float JUMP_RUN_UP_TIMEOUT_SECONDS = 1.2f;

    private const float JUMP_RUN_UP_STALL_SECONDS = 0.35f;

    private const int MAX_JUMP_RUN_UP_ATTEMPTS = 2;

    private const float JUMP_ALIGNMENT_MAX_RAD = 35f * (MathF.PI / 180f);

    private const int MAX_JUMP_FAILURES = 1;

    #endregion
}
