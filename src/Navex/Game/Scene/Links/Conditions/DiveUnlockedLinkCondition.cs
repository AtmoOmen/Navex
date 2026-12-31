using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links.Conditions;

public sealed class DiveUnlockedLinkCondition : ILinkCondition
{
    public static DiveUnlockedLinkCondition Instance { get; } = new();

    private DiveUnlockedLinkCondition()
    {
    }

    public bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    ) =>
        gameControl.IsDiveUnlocked();
}
