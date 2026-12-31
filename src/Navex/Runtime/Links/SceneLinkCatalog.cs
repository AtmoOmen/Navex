using System.Collections.Frozen;
using Navex.Core.Data;
using Navex.Game;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Models;

namespace Navex.Runtime.Links;

public sealed class SceneLinkCatalog
{
    public static SceneLinkCatalog Empty { get; } = new(FrozenDictionary<int, SceneLinkDescriptor>.Empty, LogicalLinkSet.Empty);

    private readonly FrozenDictionary<int, SceneLinkDescriptor> descriptorsByID;

    private readonly bool hasConditionalLinks;

    public LogicalLinkSet AllLinks { get; }

    public SceneLinkCatalog
    (
        IReadOnlyDictionary<int, SceneLinkDescriptor> descriptorsByID,
        LogicalLinkSet                                allLinks
    )
    {
        this.descriptorsByID = descriptorsByID.ToFrozenDictionary();
        AllLinks             = allLinks;
        hasConditionalLinks  = descriptorsByID.Values.Any(d => d.Condition != null);
    }

    public bool TryGetDescriptor
    (
        int                     linkID,
        out SceneLinkDescriptor descriptor
    ) =>
        descriptorsByID.TryGetValue(linkID, out descriptor!);

    public LogicalLinkSet FilterActive
    (
        GameControlService gameControl,
        GameWorldState     worldState
    )
    {
        if (!hasConditionalLinks ||
            AllLinks.Count == 0)
            return AllLinks;

        var active = new List<LogicalLink>(AllLinks.Count);

        foreach (var link in AllLinks.Links)
        {
            if (descriptorsByID.TryGetValue(link.ID, out var descriptor) &&
                descriptor.Condition != null                             &&
                !descriptor.Condition.IsSatisfied(gameControl, worldState))
                continue;

            active.Add(link);
        }

        return active.Count == AllLinks.Count ?
                   AllLinks :
                   new(active);
    }
}
