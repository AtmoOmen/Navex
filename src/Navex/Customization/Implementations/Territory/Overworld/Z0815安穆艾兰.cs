using DotRecast.Detour;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Core.Build;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Enums;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(815)]
public class Z0815安穆艾兰 : NavmeshCustomization
{
    public override int Version => 3;

    public override void CustomizeMesh
    (
        Navmesh    mesh,
        List<uint> festivalLayers
    )
    {
        // 新宫
        LinkPoints(mesh, new(434.5f, -106.0f, 590.0f), new(422.7f, -105.3f, 589.6f), true);

        LinkPoints(mesh, new(425.0f, -105.7f, 589.0f), new(434.7f, -105.5f, 591.1f), true);
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 新宫
        builder.AddOffMeshConnection
        (
            new(425.0f, -105.7f, 589.0f),
            new(434.7f, -105.5f, 591.1f),
            0.5f,
            true,
            0,
            NavmeshArea.ManualOffMesh,
            NavmeshPolyFlags.AllTraversable,
            NavmeshOffMeshKind.ManualOffMesh
        );

        // 尾之道
        builder.AddOffMeshConnection
        (
            new(122.31265f, 26.299103f, -194.78415f),
            new(140.46594f, 7.1558275f, -194.42236f),
            0.5f,
            false,
            0,
            NavmeshArea.ManualOffMesh,
            NavmeshPolyFlags.ManualOffMesh,
            NavmeshOffMeshKind.ManualOffMesh
        );
    }
}
