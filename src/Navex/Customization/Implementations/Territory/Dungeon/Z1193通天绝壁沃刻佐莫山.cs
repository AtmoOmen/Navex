using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Dungeon;

[CustomizationTerritory(1193)]
internal class Z1193通天绝壁沃刻佐莫山 : NavmeshCustomization
{
    public override int Version => 3;

    public override void CustomizeScene
    (
        SceneExtractor scene
    ) =>
        // remove large crystal blocking initial path, which is destroyed after first pack dies
        scene.Meshes.Remove("bg/ex5/02_ykt_y6/dun/y6d2/collision/y6d2_a1_cry03.pcb");

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        builder.AddOffMeshConnection(new(-68.47575f, 100.180214f, -14.06108f), new(-66.28407f, 100.50047f, -14.799328f), bidirectional: true);
        builder.AddOffMeshConnection(new(-66.35719f, 100.38226f, -14.468241f), new(-57.309746f, 104.38887f, -18.6654f),  bidirectional: true);

        builder.AddClientPathConnection(new(-60.596786f, 41.184914f, 52.18263f),  new(-49.127636f, 53.765175f, 38.118057f));
        builder.AddClientPathConnection(new(-49.69194f, 55.609795f, 16.1616f),    new(-66.190384f, 85.04915f, 13.934385f));
        builder.AddClientPathConnection(new(-106.27985f, 71.03789f, 43.525322f),  new(-145.49803f, 80.13396f, 41.328983f));
        builder.AddClientPathConnection(new(-52.031303f, 100.02917f, -22.83974f), new(-62.87685f, 319.26578f, -20.215199f));
    }
}
