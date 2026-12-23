using System.Diagnostics;
using System.Numerics;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class DiveStepDriver
(
    GameControlService gameControl,
    MovementInputHook  movement
)
{
    private long nextDiveTransitionTimestamp;

    public StepDriveResult DriveEnterDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (gameControl.IsDiving())
        {
            movement.Enabled = false;
            return StepDriveResult.Continue;
        }

        var entryPoint = step.Start;
        var dx         = entryPoint.X - currentPos.X;
        var dz         = entryPoint.Z - currentPos.Z;
        var horizSq    = (dx * dx)    + (dz * dz);
        var isFlying   = gameControl.IsFlying();

        if (horizSq > DIVE_ENTRY_TRIGGER_RADIUS_SQ ||
            (isFlying && currentPos.Y > entryPoint.Y + 1.5f))
        {
            var approach = isFlying ?
                               entryPoint with
                               {
                                   Y = entryPoint.Y + 0.5f
                               } :
                               entryPoint;
            movement.Enabled              = true;
            movement.DesiredPosition      = approach;
            movement.AllowVerticalControl = isFlying;
            movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
            gameControl.ResetAFKTime();
            return StepDriveResult.Continue;
        }

        var now = Stopwatch.GetTimestamp();

        if (now >= nextDiveTransitionTimestamp)
        {
            nextDiveTransitionTimestamp = now + (long)(DIVE_TRANSITION_COOLDOWN_SECONDS * Stopwatch.Frequency);
            gameControl.TryStartDive();
        }

        if (isFlying)
        {
            movement.Enabled = true;
            movement.DesiredPosition = entryPoint with
            {
                Y = entryPoint.Y - 1.5f
            };
            movement.AllowVerticalControl = true;
            movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        }
        else
            movement.Enabled = false;

        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveExitDive
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (!gameControl.IsDiving())
        {
            movement.Enabled = false;
            return StepDriveResult.Continue;
        }

        var exitAnchor = step.Start;
        var dx         = exitAnchor.X - currentPos.X;
        var dz         = exitAnchor.Z - currentPos.Z;
        var horizSq    = (dx * dx)    + (dz * dz);

        if (horizSq <= DIVE_EXIT_TRIGGER_RADIUS_SQ)
        {
            var now = Stopwatch.GetTimestamp();

            if (now >= nextDiveTransitionTimestamp)
            {
                nextDiveTransitionTimestamp = now + (long)(DIVE_TRANSITION_COOLDOWN_SECONDS * Stopwatch.Frequency);
                gameControl.TrySurface();
            }
        }

        var climbTarget = horizSq > DIVE_EXIT_TRIGGER_RADIUS_SQ ?
                              exitAnchor :
                              step.End with
                              {
                                  Y = step.End.Y + 2.0f
                              };

        movement.Enabled              = true;
        movement.DesiredPosition      = climbTarget;
        movement.AllowVerticalControl = true;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveDiveMove
    (
        NavigationStep step
    )
    {
        movement.Enabled              = true;
        movement.DesiredPosition      = step.End;
        movement.AllowVerticalControl = true;
        movement.Precision            = StepArrivalEvaluator.MIN_FINAL_TOLERANCE;
        gameControl.ResetAFKTime();
        return StepDriveResult.Continue;
    }

    #region 常量

    private const float DIVE_TRANSITION_COOLDOWN_SECONDS = 0.5f;

    private const float DIVE_ENTRY_TRIGGER_RADIUS_SQ = 2.0f * 2.0f;

    private const float DIVE_EXIT_TRIGGER_RADIUS_SQ = 2.5f * 2.5f;

    #endregion
}
