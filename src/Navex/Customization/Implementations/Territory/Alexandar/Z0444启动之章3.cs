using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;
using Navex.Core.Build.Enums;
using AABB = Navex.Core.Geometry.AABB;

namespace Navex.Customization.Implementations.Territory.Alexandar;

[CustomizationTerritory(444)]
internal class Z0444启动之章3 : NavmeshCustomization
{
    public override int Version => 6;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 下落1
        builder.AddOffMeshConnection(new(20.97561f, 35.141724f, -15.054151f), new(24.470856f, 23.111866f, -19.177319f));

        // 下落2
        builder.AddOffMeshConnection(new(16.790548f, 18f, -18.193995f), new(20.274364f, 8.826821f, -23.925808f), 2f);

        // 传送带
        builder.AddTeleportConnection(new(58.524216f, 0.011983752f, -21.014153f), new(58.992924f, -9f, -42.920166f));
    }
}
