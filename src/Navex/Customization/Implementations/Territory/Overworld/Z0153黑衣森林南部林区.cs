using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(153)]
internal class Z0153黑衣森林南部林区 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        if (scene.Meshes.TryGetValue("<plane one-sided>", out var planes))
        {
            planes.Instances.RemoveAll(instance => instance.WorldTransform.Row1.Y is > 3 and < 4);
        }
    }
}
