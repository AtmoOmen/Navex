using Navex.Game;
using Navex.Hosting;
using Navex.Movement.Execution;
using Navex.UI.Debug.Common;

namespace Navex.UI.Views;

internal sealed class WaypointOverlayRenderer
(
    PluginConfigStore    configStore,
    GameWorldState       worldState,
    MovementPlanExecutor movementExecutor,
    DebugDrawer          debugDrawer
)
{
    public void Draw()
    {
        if (!configStore.Current.ShowWaypoints)
            return;

        var player = worldState.LocalPlayer;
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
