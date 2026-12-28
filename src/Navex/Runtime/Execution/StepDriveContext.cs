using System.Diagnostics;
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
    private long nextJumpAllowedTimestamp;

    public GameWorldState WorldState =>
        worldState;

    public GameControlService GameControl =>
        gameControl;

    public MovementInputHook Movement =>
        movement;

    public void DriveTo
    (
        Vector3 target,
        bool    allowVertical
    )
    {
        movement.Enabled              = true;
        movement.DesiredPosition      = target;
        movement.AllowVerticalControl = allowVertical;
        movement.Precision            = StepArrivalEvaluator.FINAL_STOP_PRECISION;
        gameControl.ResetAFKTime();
    }

    public void StopMovement()
    {
        movement.Enabled = false;
        gameControl.ResetAFKTime();
    }

    public bool TryExecuteJump()
    {
        var now = Stopwatch.GetTimestamp();

        if (now < nextJumpAllowedTimestamp ||
            !gameControl.CanJump())
            return false;

        gameControl.ExecuteJump();
        nextJumpAllowedTimestamp = now + (long)(JUMP_COOLDOWN_SECONDS * Stopwatch.Frequency);
        return true;
    }

    #region 常量

    private const float JUMP_COOLDOWN_SECONDS = 0.55f;

    #endregion
}
