using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Game.Scene;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Models;

namespace Navex.Runtime.Links;

public static class SceneLinkAssembler
{
    public static SceneLinkCatalog BuildCatalog
    (
        SceneDefinition      scene,
        NavmeshCustomization customization
    )
    {
        var manualLinks = BuildManualLinks(customization);
        var totalCount  = manualLinks.Count + scene.AutoLinks.Count;

        if (totalCount == 0)
            return SceneLinkCatalog.Empty;

        var links       = new List<LogicalLink>(totalCount);
        var descriptors = new Dictionary<int, SceneLinkDescriptor>(scene.AutoLinks.Count);

        links.AddRange(manualLinks.Links);

        var nextAutoID = -1;

        foreach (var autoLink in scene.AutoLinks)
        {
            var id = nextAutoID--;
            descriptors[id] = autoLink;
            links.Add
            (
                new
                (
                    id,
                    autoLink.Start,
                    autoLink.End,
                    autoLink.Kind,
                    autoLink.Bidirectional,
                    autoLink.DistanceScale,
                    autoLink.FixedPenalty,
                    autoLink.Domains
                )
            );
        }

        return new(descriptors, new(links));
    }

    public static LogicalLinkSet BuildManualLinks
    (
        NavmeshCustomization customization
    )
    {
        var builder = new OffMeshConnectionBuilder();
        customization.CustomizeOffMeshConnections(builder);
        var built = builder.Build();

        if (built.Count == 0)
            return LogicalLinkSet.Empty;

        var links = new List<LogicalLink>(built.Count);

        foreach (var conn in built)
        {
            var kind = (NavmeshOffMeshKind)conn.Kind switch
            {
                NavmeshOffMeshKind.Teleport            => LogicalLinkKind.Teleport,
                NavmeshOffMeshKind.ClientPath          => LogicalLinkKind.ClientPath,
                NavmeshOffMeshKind.GeneratedDropDown   => LogicalLinkKind.Drop,
                NavmeshOffMeshKind.GeneratedUpwardJump => LogicalLinkKind.Jump,
                _                                      => LogicalLinkKind.Shortcut
            };

            var distanceScale = kind is LogicalLinkKind.Teleport or LogicalLinkKind.ClientPath ?
                                    0f :
                                    1f;
            var domains = kind == LogicalLinkKind.Teleport ?
                              NavigationDomainMask.All :
                              NavigationDomainMask.Ground;

            links.Add
            (
                new
                (
                    conn.UserId,
                    conn.Start,
                    conn.End,
                    kind,
                    conn.Bidirectional,
                    distanceScale,
                    DEFAULT_FIXED_PENALTY,
                    domains
                )
            );
        }

        return new(links);
    }

    #region 常量

    private const float DEFAULT_FIXED_PENALTY = 0.5f;

    #endregion
}
