using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Navex.Game;

public sealed class GameControlService
{
    public unsafe void ResetAFKTime()
    {
        var module = UIModule.Instance()->GetInputTimerModule();
        module->AfkTimer          = 0;
        module->ContentInputTimer = 0;
        module->InputTimer        = 0;
    }

    public unsafe bool CanJump()
    {
        var actionManager = ActionManager.Instance();
        return actionManager                                               != null &&
               actionManager->GetActionStatus(ActionType.GeneralAction, 2) == 0;
    }

    public unsafe void ExecuteJump() =>
        ActionManager.Instance()->UseAction(ActionType.GeneralAction, 2);
}
