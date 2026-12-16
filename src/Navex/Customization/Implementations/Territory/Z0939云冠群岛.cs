using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Customization.Extensions;
using Navex.Game.Scene;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Enums;

namespace Navex.Customization.Implementations.Territory;

[CustomizationTerritory(939)]
internal class Z0939云冠群岛 : NavmeshCustomization
{
    public override int Version => 1;

    public override GroundBuildOptions CustomizeGroundOptions
    (
        SceneDefinition    definition,
        GroundBuildOptions options
    ) =>
        options with
        {
            GenerateClimbDownLinks = false
        };

    public override void CustomizeScene(SceneExtractor scene) =>
        scene.InsertWallCollider
        (
            new(4.5764923f, 4.3499985f),
            new(186.903f, 89.131f, 574.0929f),
            -93.99205f,
            true,
            PrimitiveFlags.ForceUnwalkable
        );
}
