using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(1187)]
internal class Z1187奥阔帕恰山 : NavmeshCustomization
{
    public override int Version => 4;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    ) =>
        // 瓦丘恩佩洛到休养所
        builder.AddTeleportConnection(new(431.9f, -143.7f, -302.7f), new(456.9f, -131.7f, -294.4f), bidirectional: true);
}
