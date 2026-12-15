using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization.Implementations.Territory.PVP;

[CustomizationTerritory(250)]
internal class Z0250狼狱停船场 : NavmeshCustomization
{
    public override int Version => 1;

    public override bool IsFlyingSupported
    (
        SceneDefinition definition
    ) => false; // this is unflyable, despite intended use being 1
}
