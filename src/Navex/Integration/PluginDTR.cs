using Dalamud.Game.Gui.Dtr;
using Dalamud.Plugin.Services;
using Navex.Hosting;
using Navex.Runtime;
using Navex.UI;

namespace Navex.Integration;

internal sealed class PluginDTR
(
    IDtrBar                dtrBar,
    PluginConfigStore      configStore,
    NavDataLoader          dataLoader,
    NavigationService      navigationService,
    NavigationMoveExecutor moveExecutor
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
        {
            return;
        }

        var config = configStore.Current;
        dtrBarEntry.Shown = config.EnableDTR;

        if (!dtrBarEntry.Shown)
        {
            return;
        }

        var text           = new Localization(config.UILanguage);
        var groundProgress = dataLoader.GroundLoadProgress;
        var flightProgress = dataLoader.FlightLoadProgress;

        string meshStatus;

        if (groundProgress >= 0f)
        {
            meshStatus = $"{groundProgress * 100f:f0}%";
        }
        else if (dataLoader.IsGroundReady)
        {
            meshStatus = flightProgress >= 0f ?
                             $"{text.Ready} (F {flightProgress * 100f:f0}%)" :
                             text.Ready;
        }
        else
        {
            meshStatus = text.NotReady;
        }

        var statusText  = $"{text.Navigation}: {meshStatus}";
        var activeCount = navigationService.ActiveQueryCount;

        if (activeCount > 0)
        {
            statusText += $" | {text.Queries}: {activeCount}";
        }

        if (moveExecutor.IsRunning)
        {
            statusText += $" | {text.Moving}";
        }

        dtrBarEntry.Text = statusText;
    }
}
