using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;
using Navex.Runtime;
using Navex.UI;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace Navex.Integration;

internal sealed class PluginDTR
(
    IDtrBar                dtrBar,
    IChatGui               chatGui,
    PluginConfigStore      configStore,
    GameWorldState         worldState,
    NavDataLoader          dataLoader,
    NavigationService      navigationService,
    NavigationMoveExecutor moveExecutor,
    WindowHost             windowHost
)
    : IPluginLifecycle
{
    private IDtrBarEntry? dtrBarEntry;

    private string lastSignature = string.Empty;

    public void Start()
    {
        dtrBarEntry         = dtrBar.Get("Navex");
        dtrBarEntry.OnClick = OnClick;
        lastSignature       = string.Empty;
    }

    public void Stop()
    {
        if (dtrBarEntry != null)
        {
            dtrBarEntry.OnClick = null;
            dtrBarEntry.Remove();
            dtrBarEntry = null;
        }

        lastSignature = string.Empty;
    }

    public void Update()
    {
        if (dtrBarEntry == null)
            return;

        var config = configStore.Current;
        dtrBarEntry.Shown = config.EnableDTR;

        if (!dtrBarEntry.Shown)
            return;

        var groundPct = dataLoader.GroundLoadProgress >= 0f ?
                            (int)MathF.Round(dataLoader.GroundLoadProgress * 100f) :
                            -1;
        var flightPct = dataLoader.FlightLoadProgress >= 0f ?
                            (int)MathF.Round(dataLoader.FlightLoadProgress * 100f) :
                            -1;
        var moveState   = moveExecutor.GetState();
        var diag        = moveExecutor.GetDiagnostics();
        var activeQuery = navigationService.ActiveQueryCount;
        var territoryID = worldState.CurrentTerritoryID;
        var groundReady = dataLoader.IsGroundReady;
        var flightReady = dataLoader.IsFlightReady;

        var signature =
            $"{(int)config.UILanguage}|{config.ShowDTRPrefix}|{(int)config.DTRIdleLeftClick}|{(int)config.DTRMovingLeftClick}|{(int)config.DTRMovingRightClick}|{territoryID}|{groundReady}|{flightReady}|{groundPct}|{flightPct}|{(int)moveState}|{diag.RemainingWaypointCount}|{activeQuery}";

        if (string.Equals(signature, lastSignature, StringComparison.Ordinal))
            return;

        lastSignature = signature;

        var loc = new Localization(config.UILanguage);
        dtrBarEntry.Text    = BuildEntryText(loc, config, moveState, groundReady, groundPct, flightPct);
        dtrBarEntry.Tooltip = BuildTooltip(loc, config, territoryID, moveState, diag, groundReady, flightReady, groundPct, flightPct, activeQuery);
    }

    private void OnClick
    (
        DtrInteractionEvent interaction
    )
    {
        var config   = configStore.Current;
        var isMoving = moveExecutor.IsBusy;
        var isRight  = interaction.ClickType == MouseClickType.Right;

        DTRClickAction action;

        if (isMoving)
        {
            action = isRight ?
                         config.DTRMovingRightClick :
                         config.DTRMovingLeftClick;
        }
        else
        {
            action = isRight ?
                         DTRClickAction.None :
                         config.DTRIdleLeftClick;
        }

        ExecuteClickAction(action);
    }

    private void ExecuteClickAction
    (
        DTRClickAction action
    )
    {
        switch (action)
        {
            case DTRClickAction.ToggleMainWindow:
                windowHost.IsOpen ^= true;
                break;

            case DTRClickAction.TogglePause:
                if (moveExecutor.IsBusy)
                    moveExecutor.MovementAllowed = !moveExecutor.MovementAllowed;

                break;

            case DTRClickAction.StopMovement:
                moveExecutor.Stop();
                break;

            case DTRClickAction.ReloadNavmesh:
                dataLoader.Reload(true);
                break;

            case DTRClickAction.MoveToFlag:
                ExecuteMoveToFlag();
                break;
        }
    }

    private void ExecuteMoveToFlag()
    {
        var loc          = new Localization(configStore.Current.UILanguage);
        var preferFlight = GameControlService.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly;
        var status       = navigationService.TryResolveFlagPoint(out var destination, preferFlight);

        switch (status)
        {
            case NavigationService.FlagResolveStatus.Success:
                moveExecutor.MoveTo(destination, preferFlight);
                return;

            case NavigationService.FlagResolveStatus.NoFlag:
                chatGui.PrintError($"[Navex] {loc.CommandNoFlag}");
                return;

            case NavigationService.FlagResolveStatus.DifferentTerritory:
                chatGui.PrintError($"[Navex] {loc.CommandFlagDifferentTerritory}");
                return;

            case NavigationService.FlagResolveStatus.NavDataNotReady:
                chatGui.PrintError($"[Navex] {loc.CommandNavmeshNotReady}");
                return;

            default:
                chatGui.PrintError($"[Navex] {loc.CommandFlagUnresolvable}");
                return;
        }
    }

    private static SeString BuildEntryText
    (
        Localization        loc,
        PluginConfig        config,
        NavigationMoveState moveState,
        bool                groundReady,
        int                 groundPct,
        int                 flightPct
    )
    {
        using var rented  = new RentedSeStringBuilder();
        var       builder = rented.Builder;
        builder.AppendIcon((uint)BitmapFontIcon.FlyZone);

        builder.Append
        (
            config.ShowDTRPrefix ?
                "Navex " :
                string.Empty
        );

        var statusLabel = ResolveCompactStatus(loc, moveState, groundReady, groundPct, flightPct);
        builder.Append(statusLabel);
        return builder.ToReadOnlySeString().ToDalamudString();
    }

    private static string ResolveCompactStatus
    (
        Localization        loc,
        NavigationMoveState moveState,
        bool                groundReady,
        int                 groundPct,
        int                 flightPct
    ) => moveState switch
    {
        NavigationMoveState.Paused   => loc.Paused,
        NavigationMoveState.Moving   => loc.Moving,
        NavigationMoveState.Planning => loc.Planning,
        _                            => ResolveMeshStatus(loc, groundReady, groundPct, flightPct)
    };

    private static string ResolveMeshStatus
    (
        Localization loc,
        bool         groundReady,
        int          groundPct,
        int          flightPct
    )
    {
        if (groundPct >= 0)
            return $"{groundPct}%";

        if (!groundReady)
            return loc.NotReady;

        return flightPct >= 0 ?
                   $"{loc.Ready} · {flightPct}%" :
                   loc.Ready;
    }

    private SeString BuildTooltip
    (
        Localization              loc,
        PluginConfig              config,
        uint                      territoryID,
        NavigationMoveState       moveState,
        NavigationMoveDiagnostics diag,
        bool                      groundReady,
        bool                      flightReady,
        int                       groundPct,
        int                       flightPct,
        int                       activeQuery
    )
    {
        var territory     = worldState.GetLuminaRow<TerritoryType>(territoryID);
        var territoryName = territory?.PlaceName.ValueNullable?.Name.ExtractText();

        if (string.IsNullOrWhiteSpace(territoryName))
            territoryName = loc.UnknownZone;

        var groundText = FormatNavState(loc, groundReady, groundPct);
        var flightText = FormatNavState(loc, flightReady, flightPct);

        var lines = new List<string>
        {
            $"Navex · {territoryName}",
            $"{loc.GroundLabel}: {groundText} | {loc.FlightLabel}: {flightText}"
        };

        if (moveState != NavigationMoveState.Idle)
        {
            var moveLabel = moveState switch
            {
                NavigationMoveState.Paused   => loc.Paused,
                NavigationMoveState.Planning => loc.Planning,
                _                            => loc.Moving
            };

            var moveLine = diag.RemainingWaypointCount > 0 ?
                               $"{moveLabel} ({loc.WaypointsRemaining}: {diag.RemainingWaypointCount})" :
                               moveLabel;
            lines.Add(moveLine);
        }

        if (activeQuery > 0)
            lines.Add($"{loc.Queries}: {activeQuery}");

        if (moveState != NavigationMoveState.Idle)
        {
            if (config.DTRMovingLeftClick != DTRClickAction.None)
                lines.Add($"{loc.LeftClickHint}: {loc.FormatDTRClickAction(config.DTRMovingLeftClick)}");

            if (config.DTRMovingRightClick != DTRClickAction.None)
                lines.Add($"{loc.RightClickHint}: {loc.FormatDTRClickAction(config.DTRMovingRightClick)}");
        }
        else if (config.DTRIdleLeftClick != DTRClickAction.None)
            lines.Add($"{loc.LeftClickHint}: {loc.FormatDTRClickAction(config.DTRIdleLeftClick)}");

        using var rented = new RentedSeStringBuilder();
        rented.Builder.Append(string.Join("\n", lines));

        return rented.Builder.ToReadOnlySeString().ToDalamudString();
    }

    private static string FormatNavState
    (
        Localization loc,
        bool         ready,
        int          progressPct
    )
    {
        if (progressPct >= 0)
            return $"{loc.Building} ({progressPct}%)";

        return ready ?
                   loc.Ready :
                   loc.NotReady;
    }
}
