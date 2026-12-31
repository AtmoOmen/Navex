using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class LocomotionReconciler
{
    private readonly StepDriveContext          context;
    private readonly JumpStepDriver            jumpDriver;
    private readonly FlightStepDriver          flightDriver;
    private readonly DiveStepDriver            diveDriver;
    private readonly TransferStepDriver        transferDriver;
    private readonly GroundObstructionResolver groundObstructionResolver = new();

    public LocomotionReconciler
    (
        NavDataStore       dataStore,
        GameWorldState     worldState,
        GameControlService gameControl,
        MovementInputHook  movement,
        IPluginLog         log
    )
    {
        context        = new(worldState, gameControl, movement);
        jumpDriver     = new(context);
        flightDriver   = new(context, log);
        diveDriver     = new(context);
        transferDriver = new(context, dataStore);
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
        transferDriver.Reset();
        groundObstructionResolver.Reset();
    }

    public bool HasPostTransferDomainMismatch
    (
        NavigationStep nextStep
    ) =>
        context.GameControl.IsDiving() ?
            nextStep.Action is NavigationActionKind.Fly or NavigationActionKind.Takeoff or NavigationActionKind.Land or NavigationActionKind.Walk
                or NavigationActionKind.Jump :
            nextStep.Action is NavigationActionKind.DiveMove or NavigationActionKind.ExitDive;

    public bool ShouldHandoffToTransfer
    (
        NavigationStep transferStep,
        Vector3        currentPos
    ) =>
        transferDriver.ShouldHandoffToTransfer(transferStep, currentPos);

    public StepDriveResult Drive
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       prevPos
    )
    {
        var gameControl = context.GameControl;
        var step        = steps[activeStepIndex];
        var isFinalStep = activeStepIndex == steps.Count - 1;
        var isFlying    = gameControl.IsFlying();
        var isDiving    = gameControl.IsDiving();

        if (!step.Action.IsTransfer)
            gameControl.CancelAutoControl();

        switch (step.Action)
        {
            case NavigationActionKind.Takeoff:
                return flightDriver.DriveTakeoff(step, currentPos, isFinalStep);

            case NavigationActionKind.Fly:
                return isFlying ?
                           DriveContinuous(steps, activeStepIndex, currentPos, prevPos) :
                           flightDriver.DriveTakeoff(step, currentPos, isFinalStep);

            case NavigationActionKind.Land:
                return flightDriver.DriveLand(step, currentPos);

            case NavigationActionKind.DiveMove:
                if (isDiving)
                    return DriveContinuous(steps, activeStepIndex, currentPos, prevPos);

                context.StopMovement();
                return StepDriveResult.Repath("水下移动阶段已脱离潜水状态", false);

            case NavigationActionKind.EnterDive:
                return diveDriver.DriveEnterDive(step, currentPos);

            case NavigationActionKind.ExitDive:
                return diveDriver.DriveExitDive(step, currentPos);

            case NavigationActionKind.Teleport:
            case NavigationActionKind.ClientPath:
            case NavigationActionKind.GimmickJump:
                return transferDriver.Drive(step, currentPos, isFlying || isDiving);

            case NavigationActionKind.Jump:
                if (!isFlying)
                {
                    NavigationStep? nextStep = activeStepIndex + 1 < steps.Count ?
                                                   steps[activeStepIndex + 1] :
                                                   null;
                    return jumpDriver.Drive(step, nextStep, currentPos, prevPos, isFinalStep);
                }

                jumpDriver.Reset();
                return flightDriver.DriveLand(step, currentPos);

            default:
                return isFlying ?
                           flightDriver.DriveLand(step, currentPos) :
                           DriveContinuous(steps, activeStepIndex, currentPos, prevPos);
        }
    }

    private StepDriveResult DriveContinuous
    (
        IReadOnlyList<NavigationStep> steps,
        int                           activeStepIndex,
        Vector3                       currentPos,
        Vector3                       prevPos
    )
    {
        var isAerial = ContinuousPathFollower.IsAerialContinuousAction(steps[activeStepIndex].Action);
        var currentSpeed = isAerial ?
                               0f :
                               context.GameControl.GetCurrentMoveSpeed();
        var dir = ContinuousPathFollower.ComputeSteeringDirection(steps, activeStepIndex, currentPos, currentSpeed);

        if (!isAerial)
        {
            var resolution = groundObstructionResolver.Resolve(steps, activeStepIndex, currentPos, prevPos, dir, context.GameControl);
            dir = resolution.SteeringDirection;

            if (resolution.ShouldJump)
                context.TryExecuteJump();
        }

        context.DriveDirection(dir);
        return StepDriveResult.Continue;
    }
}
