using Navex.Core.Build;
using Navex.Customization.Abstractions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Scene;

public class Overworld : SceneNavmeshCustomization
{
    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        definition.TerritoryIntendedUse == 1;

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.AgentRadius = 1f;
}
