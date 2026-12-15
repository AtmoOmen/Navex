using Navex.Customization.Abstractions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Scene;

public class DeepDungeon : SceneNavmeshCustomization
{
    public override int Version => 1;

    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        definition.TerritoryIntendedUse == 31;
}
