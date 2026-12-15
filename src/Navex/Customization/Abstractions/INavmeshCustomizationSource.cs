using Navex.Game.Scene;

namespace Navex.Customization.Abstractions;

public interface INavmeshCustomizationSource
{
    NavmeshCustomization Default { get; }

    bool TryGetForTerritory
    (
        uint                      territoryID,
        out NavmeshCustomization? customization
    );

    NavmeshCustomization GetForTerritory
    (
        uint territoryID
    );

    NavmeshCustomization ResolveForScene
    (
        SceneDefinition       scene,
        NavmeshCustomization? territoryOverride = null
    );
}
