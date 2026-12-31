using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Navex.Game.Scene.Links.Abstracts;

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
        var framework = EventFramework.Instance();

        if (framework == null)
            return false;

        var handler = framework->GetEventHandlerById(EventID);
        return handler                                != null &&
               *((byte*)handler + ACTIVE_FLAG_OFFSET) != 0;
    }

    #region 常量

    private const int ACTIVE_FLAG_OFFSET = 0x1B9;

    #endregion
}
