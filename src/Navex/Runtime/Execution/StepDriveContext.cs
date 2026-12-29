using System.Numerics;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class StepDriveContext
(
    GameWorldState     worldState,
    GameControlService gameControl,
    MovementInputHook  movement
)
{
    public GameWorldState WorldState =>
        worldState;

    public GameControlService GameControl =>
        gameControl;

    public MovementInputHook Movement =>
        movement;

    public void DriveDirection
    (
        Vector3 worldDirection
    )
    {
        movement.Enabled              = true;
        movement.DesiredMoveDirection = worldDirection;
        gameControl.ResetAFKTime();
    }

    public void DriveTo
    (
        Vector3 target,
        Vector3 currentPos,
        bool    allowVertical
    )
    {
        var dir = target - currentPos;

        if (!allowVertical)
            dir.Y = 0f;

        DriveDirection(dir);
    }

    public void StopMovement()
    {
        movement.DesiredMoveDirection = Vector3.Zero;
        movement.Enabled              = false;
        gameControl.ResetAFKTime();
    }

    public bool TryExecuteJump()
    {
        if (gameControl.IsJumping() ||
            !gameControl.CanJump())
            return false;

        gameControl.ExecuteJump();
        return true;
    }
}
