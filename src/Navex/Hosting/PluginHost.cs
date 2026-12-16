using Dalamud.Plugin.Services;
using Navex.Integration;
using Navex.Runtime;

namespace Navex.Hosting;

internal sealed class PluginHost
(
    IFramework                    framework,
    IEnumerable<IPluginLifecycle> lifecycles,
    NavDataLoader                 dataLoader,
    NavigationMoveExecutor        moveExecutor,
    PluginDTR                     dtrProvider
)
    : IDisposable
{
    private readonly IPluginLifecycle[] lifecycleList = [.. lifecycles];

    private bool started;

    public void Start()
    {
        if (started)
        {
            return;
        }

        started = true;

        foreach (var lifecycle in lifecycleList)
        {
            lifecycle.Start();
        }

        framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        if (!started)
        {
            return;
        }

        started          =  false;
        framework.Update -= OnUpdate;

        for (var i = lifecycleList.Length - 1; i >= 0; --i)
        {
            lifecycleList[i].Stop();
        }
    }

    private void OnUpdate
    (
        IFramework currentFramework
    )
    {
        dataLoader.Update();
        moveExecutor.Update();
        dtrProvider.Update();
    }
}
