using Navex.Core.Build.Abstractions;
using Navex.Customization.Abstractions;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Scene;

public class Content : SceneNavmeshCustomization
{
    public override bool Matches
    (
        SceneDefinition definition
    ) =>
        definition.TerritoryContentFinderConditionID > 0;

    public override GroundBuildOptions CustomizeGroundOptions
    (
        SceneDefinition    definition,
        GroundBuildOptions options
    ) =>
        options with
        {
            GenerateEdgeJumpLinks = true
        };
}
