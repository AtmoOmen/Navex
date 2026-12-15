using DotRecast.Recast;
using Navex.Core.Build;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Dungeon;

[CustomizationTerritory(1041)]
internal class Z1041休养胜地布雷福洛克斯野营地 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.Partitioning = RcPartition.MONOTONE;
}
