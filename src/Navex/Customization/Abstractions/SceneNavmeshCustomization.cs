using Navex.Game.Scene;

namespace Navex.Customization.Abstractions;

public abstract class SceneNavmeshCustomization : NavmeshCustomization
{
    public abstract bool Matches
    (
        SceneDefinition definition
    );
}
