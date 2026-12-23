using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class LocomotionReconciler
(
    GameWorldState     worldState,
    GameControlService gameControl,
    MovementInputHook  movement,
    IPluginLog         log
)
{
    private readonly JumpStepDriver   jumpDriver   = new(worldState, gameControl, movement);
    private readonly FlightStepDriver flightDriver = new(gameControl, movement, log);
    private readonly DiveStepDriver   diveDriver   = new(gameControl, movement);

    public string JumpPhaseName =>
        jumpDriver.PhaseName;

    public int JumpFailCount =>
        jumpDriver.FailCount;

    public int TakeoffFailCount =>
        flightDriver.TakeoffFailCount;

    public void ResetAll()
    {
        jumpDriver.Reset();
        flightDriver.ResetStepState();
    }

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        gameControl.CancelAutoControl();

        var isFlying = gameControl.IsFlying();
        var isDiving = gameControl.IsDiving();

        switch (step.Action)
        {
            case NavigationActionKind.Takeoff:
            case NavigationActionKind.Fly:
                return isFlying ?
                           flightDriver.DriveFlight(step, currentPos) :
                           flightDriver.DriveTakeoff(step, currentPos);

            case NavigationActionKind.Land:
                return isFlying ?
                           flightDriver.DriveAerialApproachAndLand(step, currentPos, true) :
                           DriveGroundWalk(step);

            case NavigationActionKind.DiveMove:
                if (!isDiving)
                {
                    movement.Enabled = false;
                    return StepDriveResult.Repath("水下移动阶段已脱离潜水状态", false);
                }

                return diveDriver.DriveDiveMove(step);

            case NavigationActionKind.EnterDive:
                return diveDriver.DriveEnterDive(step, currentPos);

            case NavigationActionKind.ExitDive:
                return diveDriver.DriveExitDive(step, currentPos);

            case NavigationActionKind.Teleport:
            case NavigationActionKind.ClientPath:
                return DriveTransfer(step, currentPos, isFlying || isDiving);

            case NavigationActionKind.Jump:
                if (isFlying)
                {
                    jumpDriver.Reset();
                    return flightDriver.DriveAerialApproachAndLand(step, currentPos, false);
                }

                return jumpDriver.Drive(step, currentPos);

            default:
                return isFlying ?
                           flightDriver.DriveAerialApproachAndLand(step, currentPos, false) :
                           DriveGroundWalk(step);
        }
    }

    private StepDriveResult DriveGroundWalk
    (
        NavigationStep step
    )
    {
        movement.Enabled              = true;
        movement.DesiredPosition      = step.End;
        movement.AllowVerticalControl = false;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    private StepDriveResult DriveTransfer
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        if (!movement.NativeInputAllowed)
        {
            movement.Enabled = false;
            gameControl.ResetAFKTime();
            return StepDriveResult.PauseTimer;
        }

        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;
        var distToStartSq = allowVertical ?
                                Vector3.DistanceSquared(currentPos, step.Start) :
                                (dxStart * dxStart) + (dzStart * dzStart);
        var target = distToStartSq > 0.75f * 0.75f ?
                         step.Start :
                         step.End;

        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = allowVertical;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }
}
