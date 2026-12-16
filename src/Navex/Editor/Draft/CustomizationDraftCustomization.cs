using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Customization.Attributes;
using Navex.Game.Scene;

namespace Navex.Editor.Draft;

[CustomizationIgnore]
public class CustomizationDraftCustomization
(
    NavmeshCustomization baseCustomization,
    CustomizationDraft   draft
) : NavmeshCustomization
{
    public NavmeshCustomization BaseCustomization { get; } = baseCustomization;
    public CustomizationDraft   Draft             { get; } = draft;

    public override int Version
    {
        get
        {
            var hash = 0x811C9DC5u;
            hash = Fnv1A(hash, BaseCustomization.GetType().FullName ?? BaseCustomization.GetType().Name);
            hash = Fnv1A(hash, BaseCustomization.Version);
            hash = Fnv1A(hash, Draft.ComputeVersion());
            return unchecked((int)hash);
        }
    }

    public override bool IsFlyingSupported
    (
        SceneDefinition definition
    ) =>
        Draft.FlyingSupportedOverride ?? BaseCustomization.IsFlyingSupported(definition);

    public override GroundBuildOptions CustomizeGroundOptions
    (
        SceneDefinition    definition,
        GroundBuildOptions options
    )
    {
        var current = BaseCustomization.CustomizeGroundOptions(definition, options);
        return current with
        {
            GenerateUpwardJumpLinks = Draft.GenerateUpwardJumpLinksOverride ?? current.GenerateUpwardJumpLinks,
            GenerateClimbDownLinks = Draft.GenerateClimbDownLinksOverride   ?? current.GenerateClimbDownLinks,
            GenerateEdgeJumpLinks = Draft.GenerateEdgeJumpLinksOverride     ?? current.GenerateEdgeJumpLinks
        };
    }

    public override void CustomizeScene
    (
        SceneExtractor scene
    )
    {
        BaseCustomization.CustomizeScene(scene);
        CustomizationDraftApplier.ApplyScene(scene, Draft);
    }

    public override void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
        BaseCustomization.CustomizeOffMeshConnections(builder);
        CustomizationDraftApplier.ApplyOffMeshConnections(builder, Draft);
    }

    public override void CustomizeMesh
    (
        Navmesh    mesh,
        List<uint> festivalLayers
    )
    {
        BaseCustomization.CustomizeMesh(mesh, festivalLayers);

        foreach (var link in Draft.MeshLinks)
        {
            if (!link.Enabled)
                continue;

            switch (link.Kind)
            {
                case DraftMeshLinkKind.Points:
                    LinkPoints(mesh, link.Start, link.End, link.Bidirectional, link.TraversalProfile);
                    break;
                case DraftMeshLinkKind.Shortcut:
                    LinkShortcut(mesh, link.Start, link.End, link.Bidirectional, link.TraversalProfile);
                    break;
                case DraftMeshLinkKind.ClientPath:
                    LinkClientPath(mesh, link.Start, link.End, link.Bidirectional, link.TraversalProfile);
                    break;
            }
        }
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
