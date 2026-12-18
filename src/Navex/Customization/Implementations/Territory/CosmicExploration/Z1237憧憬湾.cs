using System.Numerics;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.CosmicExploration;

[CustomizationTerritory(1237)]
internal class Z1237憧憬湾 : NavmeshCustomization
{
    public override int Version => 8;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        // annoying rock
        scene.InsertCylinderCollider(new Vector3(2, 10, 2), new Vector3(-206.5f, 29, 301.5f));

        // 阻挡绿色出发飞线入口，避免短路径误入
        string[] doubleLiners = ["bg/ffxiv/cos_c1/hou/common/collision/c1w0_03_t300a.pcb", "bg/ffxiv/cos_c1/hou/common/collision/c1w0_03_t200a.pcb"];

        foreach (var liner in doubleLiners)
        {
            if (scene.Meshes.TryGetValue(liner, out var cl))
                cl.AppendBoxPart(new(1.5f, 3.75f, 1.5f), new(4.5f, 6.25f, -1));
        }

        if (scene.Meshes.TryGetValue("bg/ffxiv/cos_c1/hou/common/collision/c1w0_03_t100a.pcb", out var mesh))
            mesh.AppendBoxPart(new(1.5f, 3.75f, 1.5f), new(0, 6.25f, -1));

        if (scene.Meshes.TryGetValue("bg/ffxiv/cos_c1/hou/common/collision/c1w0_00_bx00d.pcb", out var mesh2))
        {
            foreach (var inst in mesh2.Instances)
            {
                var transform = inst.WorldTransform;
                transform.Row1.Y *= 2;
                mesh2.UpdateInstanceTransform(inst, transform);
            }
        }
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {

        #region base liners

        // base <-> N
        builder.AddClientPathConnection(new(4.500f, 3.500f, -62.200f),    new(4.500f, 40.700f, -377.300f));
        builder.AddClientPathConnection(new(-4.500f, 40.500f, -378.800f), new(-4.500f, 3.700f, -63.700f));
        // base <-> E
        builder.AddClientPathConnection(new(62.200f, 3.500f, 4.500f),     new(377.300f, 42.700f, 4.500f));
        builder.AddClientPathConnection(new(378.800f, 42.500f, -4.500f),  new(63.700f, 3.700f, -4.500f));
        // base <-> S
        builder.AddClientPathConnection(new(-4.500f, 3.500f, 62.200f),    new(-4.500f, 37.700f, 377.300f));
        builder.AddClientPathConnection(new(4.500f, 37.500f, 378.800f),   new(4.500f, 3.700f, 63.700f));
        // base <-> W
        builder.AddClientPathConnection(new(-62.200f, 3.500f, -4.500f),   new(-377.300f, 38.700f, -4.500f));
        builder.AddClientPathConnection(new(-378.800f, 38.500f, 4.500f),  new(-63.700f, 3.700f, 4.500f));

        #endregion

        #region inner ring liners

        // N <-> NE
        builder.AddClientPathConnection(new(21.200f, 40.500f, -395.500f),   new(269.388f, 43.200f, -316.112f));
        builder.AddClientPathConnection(new(277.247f, 43.000f, -320.747f),  new(22.700f, 40.700f, -404.500f));
        // NE <-> E
        builder.AddClientPathConnection(new(306.403f, 43.000f, -272.003f),  new(395.500f, 42.700f, -22.700f));
        builder.AddClientPathConnection(new(404.500f, 42.500f, -21.200f),   new(314.262f, 43.200f, -276.638f));
        // E <-> SE
        builder.AddClientPathConnection(new(395.500f, 42.500f, 21.200f),    new(292.869f, 27.700f, 260.768f));
        builder.AddClientPathConnection(new(298.175f, 27.500f, 268.190f),   new(404.500f, 42.700f, 22.700f));
        // SE <-> S
        builder.AddClientPathConnection(new(261.825f, 27.500f, 291.810f),   new(22.700f, 37.700f, 395.500f));
        builder.AddClientPathConnection(new(21.200f, 37.500f, 404.500f),    new(267.131f, 27.700f, 299.232f));
        // S <-> SW
        builder.AddClientPathConnection(new(-21.200f, 37.500f, 395.500f),   new(-260.765f, 31.700f, 292.871f));
        builder.AddClientPathConnection(new(-268.191f, 31.500f, 298.171f),  new(-22.700f, 37.700f, 404.500f));
        // SW <-> W
        builder.AddClientPathConnection(new(-291.809f, 31.500f, 261.829f),  new(-395.500f, 38.700f, 22.700f));
        builder.AddClientPathConnection(new(-404.500f, 38.500f, 21.200f),   new(-299.235f, 31.700f, 267.129f));
        // W <-> NW
        builder.AddClientPathConnection(new(-395.500f, 38.500f, -21.200f),  new(-292.869f, 36.700f, -260.767f));
        builder.AddClientPathConnection(new(-298.175f, 36.500f, -268.189f), new(-404.500f, 38.700f, -22.700f));
        // NW <-> N
        builder.AddClientPathConnection(new(-261.825f, 36.500f, -291.809f), new(-22.700f, 40.700f, -395.500f));
        builder.AddClientPathConnection(new(-21.200f, 40.500f, -404.500f),  new(-267.131f, 36.700f, -299.231f));

        #endregion

        #region NE caves

        // NE -> downstairs
        builder.AddClientPathConnection(new(322.35117f, 43, -306.3f),     new(404.5141f, -56.8f, -375.2349f));
        // downstairs -> NE
        builder.AddClientPathConnection(new(390.42264f, -57, -394.7571f), new(308.2982f, 43.2f, -325.8215f));

        // downstairs <-> NNEE
        builder.AddClientPathConnection(new(434.172f, -57.000f, -409.888f), new(627.882f, -71.800f, -553.477f));
        builder.AddClientPathConnection(new(623.526f, -72.000f, -561.494f), new(429.538f, -56.800f, -417.748f));

        // NNEE <-> NNEEEE
        builder.AddClientPathConnection(new(652.506f, -72.000f, -551.525f), new(866.105f, -55.300f, -369.717f));
        builder.AddClientPathConnection(new(873.037f, -55.500f, -375.649f), new(660.523f, -71.800f, -555.882f));

        // NNEE -> loop
        builder.AddClientPathConnection(new(625.157f, -71.970f, -583.71f),   new(366.911f, -117.3f, -834.9056f));
        builder.AddClientPathConnection(new(388.186f, -117.470f, -848.963f), new(622.1744f, -108.3f, -944.7515f));
        builder.AddClientPathConnection(new(646.472f, -108.480f, -924.356f), new(646.622f, -71.8f, -592.223f));

        #endregion

        #region SE

        // E <-> EE
        builder.AddClientPathConnection(new(421.200f, 42.500f, 4.500f),   new(721.300f, 61.700f, 0.500f));
        builder.AddClientPathConnection(new(722.800f, 61.500f, -8.500f),  new(422.700f, 42.700f, -4.500f));
        // EE <-> SSEE
        builder.AddClientPathConnection(new(739.500f, 61.500f, 17.200f),  new(439.967f, 47.700f, 491.452f));
        builder.AddClientPathConnection(new(445.273f, 47.500f, 498.874f), new(748.500f, 61.700f, 18.700f));
        // SE <-> SSEE
        builder.AddClientPathConnection(new(291.809f, 27.500f, 298.171f), new(407.863f, 47.700f, 497.813f));
        builder.AddClientPathConnection(new(415.289f, 47.500f, 492.513f), new(299.235f, 27.700f, 292.871f));
        // SSEE <-> SS
        builder.AddClientPathConnection(new(408.923f, 47.500f, 522.493f), new(-77.300f, 53.200f, 745.500f));
        builder.AddClientPathConnection(new(-78.800f, 53.000f, 754.500f), new(414.229f, 47.700f, 529.915f));
        // S <-> SS
        builder.AddClientPathConnection(new(-4.500f, 37.500f, 421.200f),  new(-104.500f, 53.200f, 727.300f));
        builder.AddClientPathConnection(new(-95.500f, 53.000f, 728.800f), new(4.500f, 37.700f, 422.700f));

        #endregion

        #region SW crater

        // SS -> tunnel
        builder.AddClientPathConnection(new(-122.029f, 55, 740.012f), new(-316.2774f, 55.2f, 740));
        // tunnel -> SS
        builder.AddClientPathConnection(new(-317.979f, 55, 759.97f),  new(-123.75f, 55.2f, 760));

        // crater SE <-> N
        builder.AddClientPathConnection(new(-335.500f, 53.000f, 728.800f), new(-597.300f, 52.700f, 385.500f));
        builder.AddClientPathConnection(new(-598.800f, 52.500f, 394.500f), new(-344.500f, 53.200f, 727.300f));
        // crater N <-> SW
        builder.AddClientPathConnection(new(-641.200f, 52.500f, 385.500f), new(-738.500f, 93.700f, 741.300f));
        builder.AddClientPathConnection(new(-729.500f, 93.500f, 742.800f), new(-642.700f, 52.700f, 394.500f));
        // crater SW <-> SE
        builder.AddClientPathConnection(new(-712.800f, 93.500f, 768.500f), new(-362.700f, 53.200f, 754.500f));
        builder.AddClientPathConnection(new(-361.200f, 53.000f, 745.500f), new(-711.300f, 93.700f, 759.500f));

        #endregion

        #region NW

        // W <-> WW
        builder.AddClientPathConnection(new(-421.200f, 38.500f, -4.500f),   new(-676.300f, 62.700f, 5.500f));
        builder.AddClientPathConnection(new(-677.800f, 62.500f, 14.500f),   new(-422.700f, 38.700f, 4.500f));
        // NW <-> NNWW
        builder.AddClientPathConnection(new(-291.809f, 36.500f, -298.170f), new(-520.765f, 61.700f, -527.129f));
        builder.AddClientPathConnection(new(-528.191f, 61.500f, -521.829f), new(-299.235f, 36.700f, -292.870f));
        // WW <-> NNWW
        builder.AddClientPathConnection(new(-694.500f, 62.500f, -11.200f),  new(-552.869f, 61.700f, -520.768f));
        builder.AddClientPathConnection(new(-558.175f, 61.500f, -528.190f), new(-703.500f, 62.700f, -12.700f));

        #endregion

    }
}
