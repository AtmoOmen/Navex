using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.Alexandar;

[CustomizationTerritory(442)]
internal class Z0442启动之章1 : NavmeshCustomization
{
    public override int Version => 3;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 喷气
        builder.AddTeleportConnection(new(3.2f, -7.3f, 20.3f), new(2.6f, -4.2f, 3.0f),   bidirectional: true);
        builder.AddTeleportConnection(new(2.6f, -4.2f, 3.0f),  new(-4.6f, -3.4f, -1.9f), bidirectional: true);

        // 传送带
        builder.AddOffMeshConnection(new(0.1f, 12.0f, -106.5f), new(-0.0f, -23.9f, -148.1f));
    }
}
