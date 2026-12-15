using Lumina.Excel.Sheets;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Scene;
using Navex.Core.Build;

namespace Navex.Build.Custom.Implementations.Scene;

public class Overworld : SceneNavmeshCustomization
{
    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        Service.LuminaRow<TerritoryType>(definition.TerritoryID) is { TerritoryIntendedUse.RowId: 1 };

    public override void CustomizeBuildSettings
    (
        SceneDefinition definition,
        NavmeshSettings settings
    ) =>
        settings.AgentRadius = 1f;
}
