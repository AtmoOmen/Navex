using Navex.Core.Build.Enums;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Town;

[CustomizationTerritory(132)]
internal class Z0132格里达尼亚新街 : NavmeshCustomization
{
    public override int Version => 5;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        if (scene.Meshes.TryGetValue("bg/ffxiv/fst_f1/twn/common/collision/f1t0_a0_plnt1.pcb", out var mesh))
        {
            foreach (var inst in mesh.Instances)
                inst.ForceSetPrimFlags |= PrimitiveFlags.ForceUnwalkable;
        }
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    ) =>
        // Drop to the inn
        builder.AddOffMeshConnection(new(45.03f, -0.13f, 83.1f), new(46.78f, -8.5f, 91.75f));
}
