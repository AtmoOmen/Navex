namespace Navex.Game.Scene.Links.Abstracts;

public interface ILinkCondition
{
    bool IsSatisfied
    (
        GameControlService gameControl,
        GameWorldState     worldState
    );
}
