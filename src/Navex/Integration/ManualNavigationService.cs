using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Navigation.Enums;
using Navex.Hosting;
using Navex.Runtime;
using Navex.UI;

namespace Navex.Integration;

internal sealed class ManualNavigationService
(
    IChatGui               chatGui,
    PluginConfigStore      configStore,
    NavDataLoader          dataLoader,
    NavigationService      navigationService,
    NavigationMoveExecutor moveExecutor
)
{
    public void MoveToPosition
    (
        Vector3        destination,
        NavigationMode mode      = NavigationMode.Hybrid,
        float          tolerance = 0f
    )
    {
        var isReady = mode switch
        {
            NavigationMode.Ground => dataLoader.IsGroundReady,
            NavigationMode.Flight => dataLoader.IsFlightReady,
            _                     => dataLoader.IsGroundReady || dataLoader.IsFlightReady
        };

        if (!isReady)
        {
            var loc = new Localization(configStore.Current.UILanguage);
            chatGui.PrintError($"[Navex] {loc.CommandNavmeshNotReady}");
            return;
        }

        moveExecutor.MoveTo(destination, mode, tolerance, configStore.Current.AutoMountOnManualMove);
    }

    public void MoveToFlag
    (
        NavigationMode mode      = NavigationMode.Hybrid,
        float          tolerance = 0f
    )
    {
        var status = navigationService.TryResolveFlagPoint(out var destination, mode);

        if (status == NavigationService.FlagResolveStatus.Success)
        {
            moveExecutor.MoveTo(destination, mode, tolerance, configStore.Current.AutoMountOnManualMove);
            return;
        }

        var loc = new Localization(configStore.Current.UILanguage);
        var message = status switch
        {
            NavigationService.FlagResolveStatus.NoFlag             => loc.CommandNoFlag,
            NavigationService.FlagResolveStatus.DifferentTerritory => loc.CommandFlagDifferentTerritory,
            NavigationService.FlagResolveStatus.NavDataNotReady    => loc.CommandNavmeshNotReady,
            _                                                      => loc.CommandFlagUnresolvable
        };

        chatGui.PrintError($"[Navex] {message}");
    }
}
