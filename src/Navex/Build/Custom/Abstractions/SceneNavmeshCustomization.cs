using Navex.Build.Scene;

namespace Navex.Build.Custom.Abstractions;

public abstract class SceneNavmeshCustomization : NavmeshCustomization
{
    public abstract bool Matches
    (
        SceneDefinition definition
    );
}
