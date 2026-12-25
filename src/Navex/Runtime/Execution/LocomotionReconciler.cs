using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class LocomotionReconciler
{
    private readonly StepDriveContext context;
    private readonly JumpStepDriver   jumpDriver;
    private readonly FlightStepDriver flightDriver;
    private readonly DiveStepDriver   diveDriver;

    public LocomotionReconciler
    (
        GameWorldState     worldState,
        GameControlService gameControl,
        MovementInputHook  movement,
        IPluginLog         log
    )
    {
        context      = new(worldState, gameControl, movement);
        jumpDriver   = new(context);
        flightDriver = new(context, log);
        diveDriver   = new(context);
    }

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
        diveDriver.Reset();
    }

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl = context.GameControl;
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
                if (isFlying)
                    return flightDriver.DriveAerialApproachAndLand(step, currentPos, true);

                return !StepArrivalEvaluator.CanWalkToLandTarget(step, currentPos) ?
                           StepDriveResult.Repath("降落阶段提前触地且偏离目标过远", false) :
                           DriveGroundWalk(step);

            case NavigationActionKind.DiveMove:
                if (!isDiving)
                {
                    context.Movement.Enabled = false;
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
        context.DriveTo(step.End, false);
        return StepDriveResult.Continue;
    }

    private StepDriveResult DriveTransfer
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        if (!context.Movement.NativeInputAllowed)
        {
            context.StopMovement();
            return StepDriveResult.PauseTimer;
        }

        var dxStart = step.Start.X - currentPos.X;
        var dzStart = step.Start.Z - currentPos.Z;
        var distToStartSq = allowVertical ?
                                Vector3.DistanceSquared(currentPos, step.Start) :
                                (dxStart * dxStart) + (dzStart * dzStart);
        var target = distToStartSq > 0.75f * 0.75f ?
                         step.Start :
                         step.TriggerPoint ?? step.End;

        context.DriveTo(target, allowVertical);
        return StepDriveResult.Continue;
    }
}
