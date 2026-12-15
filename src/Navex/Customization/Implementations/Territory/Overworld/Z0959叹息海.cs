using DotRecast.Detour;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(959)]
internal class Z0959叹息海 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        builder.AddOffMeshConnection(new(-51, 42.5f, 466.6f),    new(-52.4f, 43.8f, 472.3f), bidirectional: true);
        builder.AddOffMeshConnection(new(112.9f, 45.5f, 460.9f), new(109.4f, 43.3f, 457.2f), bidirectional: true);
        builder.AddOffMeshConnection(new(128.7f, 52.8f, 465.5f), new(131.5f, 54.5f, 467.8f), bidirectional: true);
        builder.AddOffMeshConnection(new(308.9f, 108.5f, 26.4f), new(307.1f, 107.5f, 23.6f), bidirectional: true);
    }
}
