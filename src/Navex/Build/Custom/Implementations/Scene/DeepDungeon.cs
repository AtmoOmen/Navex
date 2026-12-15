using Lumina.Excel.Sheets;
using Navex.Build.Custom.Abstractions;
using Navex.Build.Scene;

namespace Navex.Build.Custom.Implementations.Scene;

public class DeepDungeon : SceneNavmeshCustomization
{
    public override int Version => 1;

    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        Service.LuminaRow<TerritoryType>(definition.TerritoryID) is { TerritoryIntendedUse.RowId: 31 };
}
