using DotRecast.Detour;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Custom.Attributes;
using Navex.Build.Custom.Extensions;
using Navex.Core.Build.Ground.Enums;

namespace Navex.Build.Custom.Implementations.Territory.Overworld;

[CustomizationTerritory(816)]
internal class Z0816伊尔美格 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeSettings(DtNavMeshCreateParams config) =>
        config.AddOffMeshConnection
        (
            new(503.8994f, 147.78073f, 51.210533f),
            new(520f, 147.2f, 36f),
            2f,
            true,
            0,
            NavmeshArea.ManualOffMesh,
            NavmeshPolyFlags.Ground | NavmeshPolyFlags.ManualOffMesh,
            NavmeshOffMeshKind.ManualOffMesh
        );
}
