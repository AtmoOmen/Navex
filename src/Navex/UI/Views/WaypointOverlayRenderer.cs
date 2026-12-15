using Navex.Internal;
using Navex.Movement.Execution;
using Navex.UI.Debug.Common;

namespace Navex.UI.Views;

internal sealed class WaypointOverlayRenderer
(
    PluginConfig         config,
    MovementPlanExecutor movementExecutor,
    DebugDrawer          debugDrawer
)
{
    public void Draw()
    {
        if (!config.ShowWaypoints)
            return;

        var player = Service.ObjectTable.LocalPlayer;
        if (player == null)
            return;

        var from  = player.Position;
        var color = 0xff00ff00;

        foreach (var to in movementExecutor.Waypoints)
        {
            debugDrawer.DrawWorldLine(from, to, color);
            debugDrawer.DrawWorldPointFilled(to, 3, 0xff0000ff);
            from  = to;
            color = 0xff00ffff;
        }
    }
}
