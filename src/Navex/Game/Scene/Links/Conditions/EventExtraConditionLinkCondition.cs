using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links.Conditions;

public sealed record EventExtraConditionLinkCondition
(
    uint ConditionSetID
) : ILinkCondition
{
    public unsafe bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    )
    {
        if (ConditionSetID == 0)
            return true;

        var localPlayer = Control.GetLocalPlayer();
        return localPlayer != null &&
               EventFramework.CheckEventExtraConditionSet(localPlayer, ConditionSetID);
    }
}
