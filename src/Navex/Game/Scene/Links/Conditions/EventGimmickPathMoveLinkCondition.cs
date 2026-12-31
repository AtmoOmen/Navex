using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Event;
using Navex.Game.Scene.Links.Abstracts;
using NativeEventFramework = FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework;

namespace Navex.Game.Scene.Links.Conditions;

public sealed record EventGimmickPathMoveLinkCondition
(
    uint EventID
) : ILinkCondition
{
    public unsafe bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    )
    {
        var framework = NativeEventFramework.Instance();

        if (framework == null)
            return false;

        var handler = (EventGimmickPathMoveHandler*)framework->GetEventHandlerById(EventID);
        return handler != null &&
               handler->IsConditionActive;
    }
}
