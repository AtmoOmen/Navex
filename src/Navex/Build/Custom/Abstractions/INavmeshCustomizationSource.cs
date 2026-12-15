using Navex.Build.Scene;

namespace Navex.Build.Custom.Abstractions;

public interface INavmeshCustomizationSource
{
    NavmeshCustomization ResolveForScene
    (
        SceneDefinition scene
    );
}
