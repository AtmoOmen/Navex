using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(613)]
internal class Z0613红玉海 : NavmeshCustomization
{
    public override int Version => 4;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 洞窟1
        builder.AddTeleportConnection(new(643.7f, 3.5f, -58.9f), new(636.6f, 3.9611104f, -63.3f), bidirectional: true);

        // 洞窟2
        builder.AddTeleportConnection(new(544.853f, -61.27358f, -163.34909f), new(545.4251f, -61.478912f, -155.09254f), bidirectional: true);

        // 碧玉水喷泉
        builder.AddClientPathConnection(new(565.74817f, -60.55099f, -135.02992f), new(617.6802f, 1.8672085f, -81.71452f));
    }
}
