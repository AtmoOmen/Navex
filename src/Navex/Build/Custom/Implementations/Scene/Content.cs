using Lumina.Excel.Sheets;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Scene;
using Navex.Core.Build;

namespace Navex.Build.Custom.Implementations.Scene;

public class Content : SceneNavmeshCustomization
{
    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        Service.LuminaRow<TerritoryType>(definition.TerritoryID) is { ContentFinderCondition.RowId: > 0 };

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.GenerateEdgeJumpLinks = true;
}
