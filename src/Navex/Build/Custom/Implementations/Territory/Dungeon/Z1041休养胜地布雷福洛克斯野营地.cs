using DotRecast.Recast;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Custom.Attributes;

namespace Navex.Build.Custom.Implementations.Territory.Dungeon;

[CustomizationTerritory(1041)]
internal class Z1041休养胜地布雷福洛克斯野营地 : NavmeshCustomization
{
    public override int Version => 1;

    public Z1041休养胜地布雷福洛克斯野营地() =>
        Settings.Partitioning = RcPartition.MONOTONE;
}
