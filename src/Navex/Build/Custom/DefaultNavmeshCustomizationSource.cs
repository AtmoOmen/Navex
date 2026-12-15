using Navex.Build.Custom.Abstractions;
using Navex.Build.Scene;

namespace Navex.Build.Custom;

public sealed class DefaultNavmeshCustomizationSource : INavmeshCustomizationSource
{
    public NavmeshCustomization ResolveForScene
    (
        SceneDefinition scene
    ) =>
        NavmeshCustomizationRegistry.GetForScene(scene);
}
