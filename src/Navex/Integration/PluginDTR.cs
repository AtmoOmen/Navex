using Dalamud.Game.Gui.Dtr;
using Dalamud.Plugin.Services;
using Navex.Hosting;
using Navex.Movement;
using Navex.Movement.Execution;
using Navex.Navigation;
using Navex.UI;

namespace Navex.Integration;

internal sealed class PluginDTR
(
    IDtrBar                dtrBar,
    PluginConfigStore      configStore,
    ActiveNavmeshState     navmeshState,
    NavmeshLoadPipeline    loadPipeline,
    PathfindingCoordinator pathfinding,
    AsyncMoveRequest       asyncMove,
    MovementPlanExecutor   movementExecutor
)
    : IPluginLifecycle
{
    private IDtrBarEntry? dtrBarEntry;

    public void Start() =>
        dtrBarEntry = dtrBar.Get("Navex");

    public void Stop()
    {
        dtrBarEntry?.Remove();
        dtrBarEntry = null;
    }

    public void Update()
    {
        if (dtrBarEntry == null)
            return;

        var config = configStore.Current;
        dtrBarEntry.Shown = config.EnableDTR;

        if (!dtrBarEntry.Shown)
            return;

        var text         = new Localization(config.UILanguage);
        var loadProgress = loadPipeline.LoadTaskProgress;
        var buildProgress = loadProgress >= 0 ?
                                loadProgress :
                                loadPipeline.ExternalBuildProgress;

        string meshStatus;
        if (buildProgress >= 0)
            meshStatus = $"{buildProgress * 100:f0}%";
        else
            meshStatus = navmeshState.Navmesh != null ?
                             text.Ready :
                             text.NotReady;

        var statusText         = $"{text.Navigation}: {meshStatus}";
        var pathfindInProgress = pathfinding.PathfindInProgress;
        var numQueued          = pathfinding.NumQueuedPathfindRequests;
        var asyncMoveActive    = asyncMove.TaskInProgress;
        var isMoving           = movementExecutor.Waypoints.Count > 0;

        if (pathfindInProgress ||
            numQueued > 0)
        {
            var activeCount = pathfindInProgress ?
                                  1 :
                                  0;
            statusText += $" | {text.Queries}: {activeCount}";
            if (numQueued > 0)
                statusText += $" ({text.Queued}: {numQueued})";
        }

        if (asyncMoveActive)
            statusText += $" | {text.Pathfinding}";
        if (isMoving)
            statusText += $" | {text.Moving}";

        dtrBarEntry.Text = statusText;
    }
}
