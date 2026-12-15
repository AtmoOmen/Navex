using System.Numerics;
using Navex.Core.Build;
using Navex.Core.Logging;
using Navex.Core.Navigation.Planning;
using Navex.Game;
using Navex.Hosting;

namespace Navex.Navigation;

public sealed class ActiveNavmeshState
(
    PluginConfigStore configStore,
    GameWorldState    worldState,
    INavigationLogger logger
)
{
    public string CurrentKey { get; internal set; } = string.Empty;

    public Navmesh? Navmesh { get; private set; }

    public RoutePlanner? Planner { get; private set; }

    public bool IsReady => Navmesh != null &&
                           Planner != null;

    public event Action<Navmesh?, RoutePlanner?>? Changed;

    public void SetActive
    (
        Navmesh navmesh
    )
    {
        var planner = new RoutePlanner(navmesh, new(configStore.Current.PathTolerance), logger);
        Navmesh = navmesh;
        Planner = planner;
        Changed?.Invoke(Navmesh, Planner);
    }

    public void Clear()
    {
        var previousNavmesh = Navmesh;
        var previousPlanner = Planner;

        Navmesh = null;
        Planner = null;

        if (previousNavmesh != null ||
            previousPlanner != null)
            Changed?.Invoke(null, null);

        previousPlanner?.ReleaseRetainedState();
    }

    public Vector3? FindFlagPoint()
    {
        if (Planner == null ||
            !worldState.TryGetFlagMarker(out var playerPosition, out var flagMarker))
            return null;

        return Planner.FindReachablePointOnFloor(playerPosition, flagMarker, 0);
    }
}
