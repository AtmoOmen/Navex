using Navex.Core.Data;
using Navex.UI.Debug.Common;

namespace Navex.UI.Debug.Mesh;

internal sealed class DebugFlightGraph
(
    FlightNavData flightData,
    DebugDrawer   dd
)
{
    private static readonly uint[] ComponentPalette =
    [
        0xFFF6823Bu,
        0xFF5EEAD4u,
        0xFF5EED22u,
        0xFF0BF5F5u,
        0xFFF755A8u,
        0xFF16A3F9u,
        0xFF93C5FDu,
        0xFFD8B4FEu
    ];

    public void DrawOverlay
    (
        bool  showNodes,
        bool  showPortals,
        float horizontalDistance,
        float verticalDistance
    )
    {
        if (!showNodes &&
            !showPortals)
        {
            return;
        }

        var graph     = flightData.Graph;
        var volume    = flightData.Volume;
        var playerPos = dd.WorldState.ReferencePosition;
        var maxDistSq = horizontalDistance * horizontalDistance;

        var hasPlayerNode = graph.TryFindNode(volume, playerPos, out var playerNodeIndex);

        for (var i = 0; i < graph.Nodes.Length; ++i)
        {
            ref readonly var node = ref graph.Nodes[i];
            var              dx   = node.Center.X - playerPos.X;
            var              dz   = node.Center.Z - playerPos.Z;
            var              dy   = MathF.Abs(node.Center.Y - playerPos.Y);

            if ((dx * dx) + (dz * dz) > maxDistSq ||
                dy                    > verticalDistance)
            {
                continue;
            }

            var isPlayerNode = hasPlayerNode &&
                               i == playerNodeIndex;
            var color = isPlayerNode ?
                            0xFFFFFFFFu :
                            ComponentPalette[Math.Abs(node.ComponentId) % ComponentPalette.Length];

            if (showNodes)
            {
                dd.DrawWorldPointFilled
                (
                    node.Center,
                    isPlayerNode ?
                        6f :
                        3.5f,
                    color
                );
            }

            if (showPortals)
            {
                var portals = graph.GetPortals(i);

                foreach (ref readonly var portal in portals)
                {
                    if ((uint)portal.TargetNodeIndex >= (uint)graph.Nodes.Length)
                    {
                        continue;
                    }

                    if (portal.TargetNodeIndex < i &&
                        !isPlayerNode)
                    {
                        continue;
                    }

                    var targetCenter = graph.Nodes[portal.TargetNodeIndex].Center;
                    var lineColor = isPlayerNode ?
                                        0xFF3B82F6u :
                                        color;
                    dd.DrawWorldLine
                    (
                        node.Center,
                        portal.PortalPoint,
                        lineColor,
                        isPlayerNode ?
                            2 :
                            1
                    );
                    dd.DrawWorldLine
                    (
                        portal.PortalPoint,
                        targetCenter,
                        lineColor,
                        isPlayerNode ?
                            2 :
                            1
                    );
                }
            }
        }
    }
}
