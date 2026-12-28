using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class LocomotionReconciler
{
    private readonly StepDriveContext   context;
    private readonly JumpStepDriver     jumpDriver;
    private readonly FlightStepDriver   flightDriver;
    private readonly DiveStepDriver     diveDriver;
    private readonly TransferStepDriver transferDriver;

    private Vector3 groundWalkAnchorPos;

    private long groundWalkProgressTimestamp;

    private int groundWalkHopCount;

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
        diveDriver.Reset();
        transferDriver.Reset();
        groundWalkAnchorPos         = default;
        groundWalkProgressTimestamp = 0;
        groundWalkHopCount          = 0;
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
                           DriveGroundWalk(step, currentPos);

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
            case NavigationActionKind.GimmickJump:
                return transferDriver.Drive(step, currentPos, isFlying || isDiving);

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
                           DriveGroundWalk(step, currentPos);
        }
    }

    private StepDriveResult DriveGroundWalk
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        context.DriveTo(step.End, false);

        if (step.Action != NavigationActionKind.Walk ||
            !context.Movement.NativeInputAllowed     ||
            context.GameControl.IsJumping()          ||
            step.End.Y         <= currentPos.Y       ||
            groundWalkHopCount >= MAX_GROUND_WALK_HOPS)
        {
            groundWalkProgressTimestamp = 0;
            return StepDriveResult.Continue;
        }

        var now = Stopwatch.GetTimestamp();

        if (groundWalkProgressTimestamp                              == 0 ||
            Vector3.DistanceSquared(currentPos, groundWalkAnchorPos) >= GROUND_WALK_PROGRESS_MIN_DIST_SQ)
        {
            groundWalkAnchorPos         = currentPos;
            groundWalkProgressTimestamp = now;
            return StepDriveResult.Continue;
        }

        if (Stopwatch.GetElapsedTime(groundWalkProgressTimestamp, now).TotalSeconds >= GROUND_WALK_HOP_STALL_SECONDS &&
            context.TryExecuteJump())
        {
            groundWalkHopCount++;
            groundWalkAnchorPos         = currentPos;
            groundWalkProgressTimestamp = now;
        }

        return StepDriveResult.Continue;
    }

    #region 常量

    private const float GROUND_WALK_PROGRESS_MIN_DIST_SQ = 0.10f * 0.10f;

    private const float GROUND_WALK_HOP_STALL_SECONDS = 0.40f;

    private const int MAX_GROUND_WALK_HOPS = 2;

    #endregion
}
