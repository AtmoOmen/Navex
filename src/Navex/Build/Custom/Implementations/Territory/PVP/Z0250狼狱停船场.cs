using Navex.Build.Custom.Abstractions;
using Navex.Build.Custom.Attributes;
using Navex.Build.Scene;

namespace Navex.Build.Custom.Implementations.Territory.PVP;

[CustomizationTerritory(250)]
internal class Z0250狼狱停船场 : NavmeshCustomization
{
    public override int Version => 1;

    public override bool IsFlyingSupported
    (
        SceneDefinition definition
    ) => false; // this is unflyable, despite intended use being 1
}
