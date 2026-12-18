using Navex.Core.Build.Abstractions;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Customization;

[CustomizationIgnore]
internal sealed class CompositeNavmeshCustomization
(
    IReadOnlyList<NavmeshCustomization> customizations
)
    : NavmeshCustomization
{
    private readonly bool[] overridesFlying = [.. customizations.Select(IsFlyingOverridden)];

    public override int Version
    {
        get
        {
            var hash = 0x811C9DC5u;

            foreach (var customization in customizations)
            {
                hash = Fnv1A(hash, customization.GetType().FullName ?? customization.GetType().Name);
                hash = Fnv1A(hash, customization.Version);
            }

            return unchecked((int)hash);
        }
    }

    public override GroundBuildOptions CustomizeGroundOptions
    (
        SceneDefinition    definition,
        GroundBuildOptions options
    )
    {
        var current = options;

        foreach (var customization in customizations)
            current = customization.CustomizeGroundOptions(definition, current);

        return current;
    }

    public override bool IsFlyingSupported
    (
        SceneDefinition definition
    )
    {
        var result = customizations.Count > 0 && customizations[0].IsFlyingSupported(definition);

        for (var i = 1; i < customizations.Count; ++i)
        {
            if (overridesFlying[i])
                result = customizations[i].IsFlyingSupported(definition);
        }

        return result;
    }

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        foreach (var customization in customizations)
            customization.CustomizeScene(scene);
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        foreach (var customization in customizations)
            customization.CustomizeOffMeshConnections(builder);
    }

    private static bool IsFlyingOverridden
    (
        NavmeshCustomization customization
    )
    {
        var method = customization.GetType().GetMethod(nameof(IsFlyingSupported), [typeof(SceneDefinition)]);
        return method?.DeclaringType != typeof(NavmeshCustomization);
    }

    private static uint Fnv1A
    (
        uint   hash,
        string text
    )
    {
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 0x01000193u;
        }

        return hash;
    }

    private static uint Fnv1A
    (
        uint hash,
        int  value
    )
    {
        unchecked
        {
            hash ^= (uint)value;
            hash *= 0x01000193u;
            return hash;
        }
    }
}
