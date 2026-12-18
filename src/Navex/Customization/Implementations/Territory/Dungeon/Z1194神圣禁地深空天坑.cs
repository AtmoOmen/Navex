using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.Dungeon;

[CustomizationTerritory(1194)]
internal class Z1194神圣禁地深空天坑 : NavmeshCustomization
{
    public override int Version => 2;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        builder.AddOffMeshConnection(new(-159.43634f, -51.62309f, -209.07713f), new(-169.7469f, -201.3f, -208.59708f));

        builder.AddClientPathConnection(new(100.06602f, -189.8996f, -231.05582f), new(139.63399f, -184.84326f, -294.38354f));
        builder.AddClientPathConnection(new(99.991234f, -194.8996f, -363.95795f), new(99.36945f, -191.99121f, -415.7162f));
    }
}
