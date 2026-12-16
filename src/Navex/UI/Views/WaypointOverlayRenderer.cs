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
    public void Draw()
    {
        if (!configStore.Current.ShowWaypoints)
        {
            return;
        }

        var from  = worldState.ReferencePosition;
        var color = 0xff00ff00;

        foreach (var to in moveExecutor.Waypoints)
        {
            debugDrawer.DrawWorldLine(from, to, color);
            debugDrawer.DrawWorldPointFilled(to, 3, 0xff0000ff);
            from  = to;
            color = 0xff00ffff;
        }
    }
}
