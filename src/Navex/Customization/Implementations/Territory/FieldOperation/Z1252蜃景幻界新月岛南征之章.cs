using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;

namespace Navex.Customization.Implementations.Territory.FieldOperation;

[CustomizationTerritory(1252)]
internal class Z1252蜃景幻界新月岛南征之章 : NavmeshCustomization
{
    public override int Version => 6;

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        // 大落差跳崖（超出自动跳崖 8m 上限）
        builder.AddOffMeshConnection(new(295.64f, 101.79f, 322.61f),  new(293.91f, 82.02f, 355.45f));
        builder.AddOffMeshConnection(new(307.39f, 102.88f, 311.06f),  new(339.73f, 69.75f, 321.51f));
        builder.AddOffMeshConnection(new(309.04f, 102.88f, 314.5f),   new(321.17f, 76.74f, 335.64f));
        builder.AddOffMeshConnection(new(-337.27f, 47.34f, -419.95f), new(-333.29f, 7.06f, -451.97f));
        builder.AddOffMeshConnection(new(5.23f, 106.65f, -390.92f),   new(16.14f, 25.44f, -437.46f));
        builder.AddOffMeshConnection(new(778.16f, 110f, 533.72f),     new(770.54f, 80.3f, 534.08f));
        builder.AddOffMeshConnection(new(831.25f, 98f, 722.47f),      new(822.42f, 80f, 722.53f));
    }
}
