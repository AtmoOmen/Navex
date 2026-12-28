using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Navex.Core.Data;

namespace Navex.Core.Query;

internal sealed class OverlayGraphCache<TData, TNode>
(
    NavigationDomainMask domain
) where TData : class
  where TNode : notnull
{
    public delegate bool LinkSnapper<in TContext>
    (
        TContext          context,
        LogicalLink       link,
        CancellationToken cancel,
        out TNode         startNode,
        out TNode         endNode,
        out Vector3       startPoint,
        out Vector3       endPoint
    );

    private readonly record struct SnappedLink
    (
        bool    Valid,
        TNode   StartNode,
        TNode   EndNode,
        Vector3 StartPoint,
        Vector3 EndPoint,
        float   Cost
    );

    private sealed record Snapshot
    (
        LogicalLinkSet      Links,
        OverlayGraph<TNode> Graph
    );

    private sealed class DataCache
    {
        private volatile Snapshot? latestSnapshot;

        public ConcurrentDictionary<LogicalLink, SnappedLink> SnappedLinks { get; } = new();

        public bool TryGetSnapshot
        (
            LogicalLinkSet          links,
            out OverlayGraph<TNode> graph
        )
        {
            var snapshot = latestSnapshot;

            if (snapshot != null &&
                ReferenceEquals(snapshot.Links, links))
            {
                graph = snapshot.Graph;
                return true;
            }

            graph = OverlayGraph<TNode>.Empty;
            return false;
        }

        public void SetSnapshot
        (
            LogicalLinkSet      links,
            OverlayGraph<TNode> graph
        ) =>
            latestSnapshot = new(links, graph);
    }

    private readonly ConditionalWeakTable<TData, DataCache> caches = [];

    public OverlayGraph<TNode> GetOrBuild<TContext>
    (
        TData                 data,
        LogicalLinkSet        links,
        TContext              context,
        LinkSnapper<TContext> snapper,
        CancellationToken     cancel
    )
    {
        if (links.Count == 0)
            return OverlayGraph<TNode>.Empty;

        var cache = caches.GetOrCreateValue(data);

        if (cache.TryGetSnapshot(links, out var cachedGraph))
            return cachedGraph;

        var adjacency    = new Dictionary<TNode, List<OverlayEdge<TNode>>>();
        var portalEdges  = new List<OverlayHeuristic.PortalEdge>(links.Count);
        var checkedCount = 0;

        foreach (var link in links.Links)
        {
            if ((checkedCount++ & 63) == 0)
                cancel.ThrowIfCancellationRequested();

            if ((link.Domains & domain) == 0)
                continue;

            if (!cache.SnappedLinks.TryGetValue(link, out var snapped))
            {
                snapped = snapper(context, link, cancel, out var startNode, out var endNode, out var startPoint, out var endPoint) ?
                              new(true, startNode, endNode, startPoint, endPoint, MathF.Max(MIN_LINK_COST, link.EstimateCost())) :
                              default;

                cache.SnappedLinks.TryAdd(link, snapped);
            }

            if (!snapped.Valid)
                continue;

            AddEdge(adjacency, snapped.StartNode, new(snapped.EndNode, snapped.StartPoint, snapped.EndPoint, link, snapped.Cost));
            portalEdges.Add(new(snapped.StartPoint, snapped.EndPoint, snapped.Cost));

            if (link.Bidirectional)
            {
                AddEdge(adjacency, snapped.EndNode, new(snapped.StartNode, snapped.EndPoint, snapped.StartPoint, link, snapped.Cost));
                portalEdges.Add(new(snapped.EndPoint, snapped.StartPoint, snapped.Cost));
            }
        }

        var graph = adjacency.Count == 0 ?
                        OverlayGraph<TNode>.Empty :
                        new(adjacency, [.. portalEdges]);
        cache.SetSnapshot(links, graph);
        return graph;
    }

    private static void AddEdge
    (
        Dictionary<TNode, List<OverlayEdge<TNode>>> target,
        TNode                                       fromNode,
        OverlayEdge<TNode>                          edge
    )
    {
        if (!target.TryGetValue(fromNode, out var list))
        {
            list             = [];
            target[fromNode] = list;
        }

        list.Add(edge);
    }

    #region 常量

    private const float MIN_LINK_COST = 0.01f;

    #endregion
}
