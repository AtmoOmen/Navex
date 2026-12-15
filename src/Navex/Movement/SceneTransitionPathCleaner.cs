using Dalamud.Plugin.Services;
using Navex.Hosting;
using Navex.Navigation;

namespace Navex.Movement;

internal sealed class SceneTransitionPathCleaner
(
    IClientState        clientState,
    NavmeshLoadPipeline loadPipeline,
    AsyncMoveRequest    asyncMoveRequest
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
        asyncMoveRequest.Stop();
        loadPipeline.ClearForSceneChange();
    }
}
