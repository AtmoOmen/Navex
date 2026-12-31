using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links.Conditions;

public sealed class LalafellOnlyLinkCondition : ILinkCondition
{
    public static LalafellOnlyLinkCondition Instance { get; } = new();

    private LalafellOnlyLinkCondition()
    {
    }

    public bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    ) =>
        gameControl.IsLocalPlayerLalafell();
}
