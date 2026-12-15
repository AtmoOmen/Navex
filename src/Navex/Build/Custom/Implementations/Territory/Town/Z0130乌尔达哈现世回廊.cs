using Navex.Build.Custom.Abstractions;
using Navex.Build.Custom.Attributes;
using Navex.Build.Scene;
using Navex.Core.Build.Enums;

namespace Navex.Build.Custom.Implementations.Territory.Town;

[CustomizationTerritory(130)]
internal class Z0130乌尔达哈现世回廊 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        // Force all instances of Mesh as unwalkable
        if (scene.Meshes.TryGetValue("bg/ffxiv/wil_w1/twn/common/collision/w1t0_f0_kadn1.pcb", out var mesh))
        {
            foreach (var instance in mesh.Instances)
                instance.ForceSetPrimFlags |= PrimitiveFlags.ForceUnwalkable;
        }
    }
}
