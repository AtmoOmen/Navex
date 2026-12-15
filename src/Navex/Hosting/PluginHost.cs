using Dalamud.Plugin.Services;
using Navex.Integration;
using Navex.Movement;
using Navex.Movement.Execution;
using Navex.Navigation;

namespace Navex.Hosting;

internal sealed class PluginHost
(
    IFramework                    framework,
    IEnumerable<IPluginLifecycle> lifecycles,
    NavmeshLoadPipeline           loadPipeline,
    MovementPlanExecutor          movementExecutor,
    AsyncMoveRequest              asyncMoveRequest,
    PluginDTR                     dtrProvider
)
    : IDisposable
{
    private readonly IPluginLifecycle[] lifecycleList = [.. lifecycles];
    private          bool               started;

    public void Start()
    {
        if (started)
            return;

        started = true;

        foreach (var lifecycle in lifecycleList)
            lifecycle.Start();

        framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        if (!started)
            return;

        started          =  false;
        framework.Update -= OnUpdate;

        for (var i = lifecycleList.Length - 1; i >= 0; --i)
            lifecycleList[i].Stop();
    }

    private void OnUpdate
    (
        IFramework currentFramework
    )
    {
        loadPipeline.Update();
        movementExecutor.Update();
        asyncMoveRequest.Update();
        dtrProvider.Update();
    }
}
