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
}
