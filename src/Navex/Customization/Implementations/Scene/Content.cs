using Navex.Core.Build;
using Navex.Customization.Abstractions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Scene;

public class Content : SceneNavmeshCustomization
{
    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        definition.TerritoryContentFinderConditionID > 0;

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.GenerateEdgeJumpLinks = true;
}
