using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links.Conditions;

public sealed record WKSDevGradeLinkCondition
(
    byte Mode,
    uint RequiredGrade
) : ILinkCondition
{
    public unsafe bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    )
    {
        if (Mode == 0)
            return true;

        var wks = WKSManager.Instance();

        if (wks == null ||
            !wks->IsLoaded)
            return false;

        var devGrade = wks->State.DevGrade;

        return Mode switch
        {
            1 => devGrade >= RequiredGrade,
            3 => devGrade == RequiredGrade,
            _ => false
        };
    }
}
