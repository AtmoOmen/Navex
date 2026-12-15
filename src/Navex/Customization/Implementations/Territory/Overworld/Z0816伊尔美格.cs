using DotRecast.Detour;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Core.Build.Ground.Enums;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(816)]
internal class Z0816伊尔美格 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeOffMeshConnections(OffMeshConnectionBuilder builder) =>
        builder.AddOffMeshConnection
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
