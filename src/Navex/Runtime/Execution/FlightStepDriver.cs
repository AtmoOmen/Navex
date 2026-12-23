using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class FlightStepDriver
(
    GameControlService gameControl,
    MovementInputHook  movement,
    IPluginLog         log
)
{
    private long nextJumpAllowedTimestamp;

    private long nextTakeoffAllowedTimestamp;

    private float? takeoffGroundY;

    private float? recoveryClimbTargetY;

    public int TakeoffFailCount { get; private set; }

    public void ResetStepState()
    {
        takeoffGroundY       = null;
        recoveryClimbTargetY = null;
        TakeoffFailCount     = 0;
    }

    public StepDriveResult DriveTakeoff
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        movement.Enabled = false;

        if (gameControl.IsDiving())
            return StepDriveResult.Repath("飞行或起飞阶段处于潜水状态", false);

        var status = GameControlService.GetFlightAllowedStatus();

        if (status == Control.FlightAllowedStatus.NotMounted)
        {
            takeoffGroundY = null;
            gameControl.ResetAFKTime();
            return StepDriveResult.PauseTimer;
        }

        if (status != Control.FlightAllowedStatus.CanFly)
        {
            log.Warning($"[NavigationMoveExecutor] 当前状态无法起飞，中止飞行路径: Status={status}");
            return StepDriveResult.Stop;
        }

        var now          = Stopwatch.GetTimestamp();
        var isSwimming   = gameControl.IsSwimming();
        var isMidAirJump = gameControl.IsMidAirJump();

        if (!isSwimming &&
            !isMidAirJump)
        {
            takeoffGroundY = currentPos.Y;

            if (!gameControl.IsJumping()        &&
                now >= nextJumpAllowedTimestamp &&
                gameControl.CanJump())
            {
                gameControl.ExecuteJump();
                nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
            }

            gameControl.ResetAFKTime();
            return StepDriveResult.Continue;
        }

        var groundY = takeoffGroundY ?? currentPos.Y;
        var hasClearedAir = isSwimming ||
                            currentPos.Y >= groundY + WorldCharacterPhysics.FLIGHT_NORMAL_AIR_CLEARANCE;

        if (hasClearedAir &&
            now >= nextTakeoffAllowedTimestamp)
        {
            nextTakeoffAllowedTimestamp = now + (long)(TAKEOFF_COOLDOWN_SECONDS * Stopwatch.Frequency);

            if (GameControlService.TryStartFlight())
            {
                TakeoffFailCount = 0;
                takeoffGroundY   = null;

                if (step.Action == NavigationActionKind.Fly)
                    recoveryClimbTargetY = currentPos.Y + RECOVERY_CLIMB_HEIGHT;
            }
            else
            {
                TakeoffFailCount++;

                if (TakeoffFailCount >= MAX_TAKEOFF_FAILURES)
                {
                    TakeoffFailCount = 0;
                    takeoffGroundY   = null;
                    return StepDriveResult.Repath("连续底层起飞失败", true);
                }
            }
        }

        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveFlight
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var target = step.End;

        if (step.Action == NavigationActionKind.Fly &&
            recoveryClimbTargetY is { } climbY)
        {
            if (currentPos.Y >= climbY - 0.35f)
                recoveryClimbTargetY = null;
            else
            {
                target = currentPos with
                {
                    Y = climbY
                };
            }
        }

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = true;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveAerialApproachAndLand
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           preserveAltitude
    )
    {
        var target = step.End;
        var dx     = target.X - currentPos.X;
        var dz     = target.Z - currentPos.Z;

        if ((dx * dx) + (dz * dz) > 1f)
        {
            target.Y = preserveAltitude ?
                           MathF.Max(currentPos.Y, target.Y + LAND_APPROACH_ALTITUDE) :
                           target.Y + LAND_APPROACH_ALTITUDE;
        }
        else
            target.Y -= LAND_DESCEND_OFFSET;

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = true;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    #region 常量

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    private const float TAKEOFF_COOLDOWN_SECONDS = 0.35f;

    private const int MAX_TAKEOFF_FAILURES = 3;

    private const float RECOVERY_CLIMB_HEIGHT = 2.5f;

    private const float LAND_APPROACH_ALTITUDE = 1.5f;

    private const float LAND_DESCEND_OFFSET = 1.5f;

    #endregion
}
