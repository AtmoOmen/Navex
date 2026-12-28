using System.Numerics;

namespace Navex.Core.Query;

internal sealed class OverlayGraph<TNode>
(
    Dictionary<TNode, List<OverlayEdge<TNode>>> adjacency,
    OverlayHeuristic.PortalEdge[]               portalEdges
) where TNode : notnull
{
    public static OverlayGraph<TNode> Empty { get; } = new([], []);

    public Dictionary<TNode, List<OverlayEdge<TNode>>> Adjacency { get; } = adjacency;

    public OverlayHeuristic.PortalEdge[] PortalEdges { get; } = portalEdges;

    public OverlayHeuristic BuildHeuristic
    (
        Vector3 goal
    ) =>
        OverlayHeuristic.Build(PortalEdges, goal);
}
