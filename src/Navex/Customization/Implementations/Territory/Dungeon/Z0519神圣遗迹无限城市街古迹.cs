using Navex.Core.Build;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Dungeon;

[CustomizationTerritory(519)]
internal class Z0519神圣遗迹无限城市街古迹 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.AgentMaxClimb = 0.75f;
}
