using DotRecast.Recast;
using Navex.Core.Build;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.Dungeon;

[CustomizationTerritory(363)]
internal class Z0363腐坏遗迹无限城市街古迹 : NavmeshCustomization
{
    public override int Version => 1;

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.Partitioning = RcPartition.MONOTONE;

    public override void CustomizeScene
    (
        SceneExtractor scene
    ) =>
        scene.Meshes.Remove("bg/ffxiv/fst_f1/dun/f1d5/collision/f1d5_a2_door2.pcb");
}
