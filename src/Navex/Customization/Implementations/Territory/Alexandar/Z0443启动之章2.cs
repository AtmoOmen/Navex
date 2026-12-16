using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Core.Build.Ground.Enums;

namespace Navex.Customization.Implementations.Territory.Alexandar;

[CustomizationTerritory(443)]
internal class Z0443启动之章2 : NavmeshCustomization
{
    public override int Version => 2;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    ) =>
        builder.AddOffMeshConnection
        (
            new(9.0f, 12.1f, 36.5f),
            new(-3.3f, -18.2f, 37.5f),
            0.5f,
            false,
            0,
            NavmeshArea.GeneratedDropDown,
            NavmeshPolyFlags.GeneratedDropDown,
            NavmeshOffMeshKind.GeneratedDropDown
        );
}
