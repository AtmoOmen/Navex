using System.Numerics;
using Navex.Core.Plan;
using Navex.Game;
using Navex.Hosting;
using Navex.Runtime;
using Navex.UI.Debug.Common;

namespace Navex.UI.Views;

internal sealed class WaypointOverlayRenderer
(
    PluginConfigStore      configStore,
    GameWorldState         worldState,
    NavigationMoveExecutor moveExecutor,
    DebugDrawer            debugDrawer
)
{
    private const uint UNIFORM_ACCENT_COLOR = 0xFFF6823Bu;

    private const uint ACTIVE_SEGMENT_COLOR = 0xFF60F53Bu;

    private const uint DESTINATION_RING_COLOR = 0xFF3B82F6u;

    public bool HasActivePath =>
        configStore.Current.ShowWaypoints &&
        moveExecutor.GetActivePath() != null;

    public void Draw()
    {
        var config = configStore.Current;

        if (!config.ShowWaypoints)
            return;

        var path = moveExecutor.GetActivePath();

        if (path             == null ||
            path.Steps.Count == 0)
            return;

        var startIndex = Math.Clamp(moveExecutor.GetActiveStepIndex(), 0, path.Steps.Count);

        if (startIndex >= path.Steps.Count)
            return;

        var from      = worldState.ReferencePosition;
        var thickness = Math.Clamp((int)MathF.Round(config.WaypointLineThickness), 1, 8);
        var byAction  = config.ColorWaypointsByAction;
        var showNodes = config.ShowWaypointNodes;

        for (var i = startIndex; i < path.Steps.Count; ++i)
        {
            var (action, _, to, _) = path.Steps[i];
            uint color;

            if (byAction)
                color = GetActionColor(action);
            else if (i == startIndex)
                color = ACTIVE_SEGMENT_COLOR;
            else
                color = UNIFORM_ACCENT_COLOR;

            debugDrawer.DrawWorldLine(from, to, color, thickness);

            if (showNodes &&
                i < path.Steps.Count - 1)
                debugDrawer.DrawWorldPointFilled(to, MathF.Max(2.5f, thickness * 1.15f), color);

            from = to;
        }

        var destination = path.Steps[^1].End;
        DrawDestinationMarker(destination, thickness);
    }

    private void DrawDestinationMarker
    (
        Vector3 destination,
        int     thickness
    )
    {
        const int   SEGMENTS = 20;
        const float RADIUS   = 0.45f;

        var prev = destination + new Vector3(RADIUS, 0.08f, 0f);

        for (var i = 1; i <= SEGMENTS; ++i)
        {
            var angle = MathF.Tau * i / SEGMENTS;
            var next  = destination + new Vector3(MathF.Cos(angle) * RADIUS, 0.08f, MathF.Sin(angle) * RADIUS);
            debugDrawer.DrawWorldLine(prev, next, DESTINATION_RING_COLOR, Math.Max(2, thickness));
            prev = next;
        }

        debugDrawer.DrawWorldPointFilled(destination + new Vector3(0f, 0.08f, 0f), MathF.Max(3.5f, thickness * 1.4f), 0xFFFFFFFFu);
    }

    public static uint GetActionColor
    (
        NavigationActionKind action
    ) => action switch
    {
        NavigationActionKind.Fly         => 0xFFF6C23Bu,
        NavigationActionKind.DiveMove    => 0xFFE8A438u,
        NavigationActionKind.EnterDive   => 0xFFD97706u,
        NavigationActionKind.ExitDive    => 0xFF38BDF8u,
        NavigationActionKind.Jump        => 0xFFF6823Bu,
        NavigationActionKind.Drop        => 0xFF5EEAD4u,
        NavigationActionKind.Takeoff     => 0xFF0BF5F5u,
        NavigationActionKind.Land        => 0xFF16A3F9u,
        NavigationActionKind.Teleport    => 0xFFF755A8u,
        NavigationActionKind.ClientPath  => 0xFFB6599Bu,
        NavigationActionKind.GimmickJump => 0xFF129CF3u,
        _                                => 0xFF5EED22u
    };
}
