using System.Numerics;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;
using Navex.Core.Build.Enums;

namespace Navex.Customization.Implementations.Territory.Overworld;

[CustomizationTerritory(152)]
internal class Z0152黑衣森林东部林区 : NavmeshCustomization
{
    public override int Version => 2;

    public override void CustomizeScene
    (
        SceneExtractor scene
    ) =>
        scene.InsertCylinderCollider(new Vector3(2, 2, 2), new(-40, -8, 225), PrimitiveFlags.Unlandable);
}
