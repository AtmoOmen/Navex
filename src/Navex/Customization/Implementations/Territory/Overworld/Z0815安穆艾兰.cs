using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(815)]
internal class Z0815安穆艾兰 : NavmeshCustomization
{
    public override int Version => 4;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 新宫
        builder.AddOffMeshConnection(new(425.0f, -105.7f, 589.0f), new(434.7f, -105.5f, 591.1f), bidirectional: true);

        // 尾之道
        builder.AddOffMeshConnection(new(122.31265f, 26.299103f, -194.78415f), new(140.46594f, 7.1558275f, -194.42236f));
    }
}
