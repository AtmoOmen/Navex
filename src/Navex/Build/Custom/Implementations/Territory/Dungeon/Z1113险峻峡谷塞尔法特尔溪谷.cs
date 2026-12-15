using Navex.Build.Custom.Abstractions;
using Navex.Build.Custom.Attributes;
using Navex.Build.Scene;

namespace Navex.Build.Custom.Implementations.Territory.Dungeon;

[CustomizationTerritory(1113)]
internal class Z1113险峻峡谷塞尔法特尔溪谷 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeScene
    (
        SceneExtractor scene
    ) =>
        scene.Meshes.Remove("<box>");
}
