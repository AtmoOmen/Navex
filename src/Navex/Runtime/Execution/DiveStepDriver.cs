using System.Numerics;
using Navex.Core.Plan;

namespace Navex.Runtime.Execution;

internal sealed class DiveStepDriver
(
    StepDriveContext context
)
{
    public StepDriveResult DriveEnterDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl = context.GameControl;

        if (gameControl.IsDiving())
        {
            context.StopMovement();
            return StepDriveResult.Completed;
        }

        if (gameControl.IsWarping())
        {
            context.StopMovement();
            return StepDriveResult.PauseTimer;
        }

        if (gameControl.CanEnterDive())
        {
            context.StopMovement();

            if (gameControl.IsDiveWarpReady())
                gameControl.TryStartDive();

            return StepDriveResult.PauseTimer;
        }

        context.DriveTo(step.Start, currentPos, gameControl.IsFlying());
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveExitDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl = context.GameControl;

        if (!gameControl.IsDiving())
        {
            context.StopMovement();
            return StepDriveResult.Completed;
        }

        if (gameControl.IsWarping())
        {
            context.StopMovement();
            return StepDriveResult.PauseTimer;
        }

        if (gameControl.CanExitDive())
        {
            context.StopMovement();

            if (gameControl.IsDiveWarpReady())
                gameControl.TrySurface();

            return StepDriveResult.PauseTimer;
        }

        var dx      = step.Start.X - currentPos.X;
        var dz      = step.Start.Z - currentPos.Z;
        var horizSq = (dx * dx)    + (dz * dz);
        var target = horizSq > ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE * ExecutionTuning.AERIAL_LOOKAHEAD_DISTANCE ?
                         step.Start :
                         step.End;

        context.DriveTo(target, currentPos, true);
        return StepDriveResult.Continue;
    }
}
