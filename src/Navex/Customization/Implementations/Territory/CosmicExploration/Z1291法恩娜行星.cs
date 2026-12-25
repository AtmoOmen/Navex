using System.Runtime.InteropServices;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.CosmicExploration;

[CustomizationTerritory(1291)]
internal class Z1291法恩娜行星 : NavmeshCustomization
{
    public override int Version => 9;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        if (scene.Meshes.TryGetValue("bg/ffxiv/cos_c1/hou/c1w2/collision/c1w2_03_t200a.pcb", out var cl))
        {
            // 防止从绿色飞线坡道侧面攀爬
            if (29 < cl.Parts.Count && 133 < cl.Parts[29].Vertices.Count)
            {
                var departVerts = CollectionsMarshal.AsSpan(cl.Parts[29].Vertices);
                departVerts[129].Y += 1;
                departVerts[130].Y += 1;
                departVerts[132].Y += 1;
                departVerts[133].Y += 1;
            }

            cl.AppendBoxPart(new(1.5f, 3.75f, 1.5f), new(4.5f, 6.25f, -1));
        }

        if (scene.Meshes.TryGetValue("bg/ffxiv/cos_c1/hou/c1w2/collision/c1w2_t0_roc31.pcb", out var rock))
            rock.AppendBoxPart(new(0.5f, 2, 0.5f), new(-1, 0, -0.5f));

        if (scene.Meshes.TryGetValue("bg/ffxiv/cos_c1/hou/c1w2/collision/c1w2_t0_roc32.pcb", out var rock2))
        {
            foreach (var inst in rock2.Instances)
            {
                var transform = inst.WorldTransform;
                transform.Row1.Y *= 2;
                rock2.UpdateInstanceTransform(inst, transform);
            }
        }
    }
}
