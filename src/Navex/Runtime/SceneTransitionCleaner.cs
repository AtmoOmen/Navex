using Dalamud.Plugin.Services;
using Navex.Hosting;

namespace Navex.Runtime;

internal sealed class SceneTransitionCleaner
(
    IClientState           clientState,
    NavigationMoveExecutor moveExecutor,
    NavDataLoader          dataLoader
)
    : IPluginLifecycle
{
    public void Start() =>
        clientState.TerritoryChanged += OnTerritoryChanged;

    public void Stop() =>
        clientState.TerritoryChanged -= OnTerritoryChanged;

    private void OnTerritoryChanged
    (
        uint territoryType
    )
    {
        moveExecutor.Stop();
        dataLoader.ClearForSceneChange();
    }
}
