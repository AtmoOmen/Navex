using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;
using Navex.Runtime;
using Mount = Lumina.Excel.Sheets.Mount;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;

namespace Navex.UI.Views;

internal sealed class SettingsView
(
    PluginConfigStore      configStore,
    GameWorldState         worldState,
    GameControlService     gameControl,
    NavDataLoader          dataLoader,
    NavCacheStore          cacheStore,
    NavigationMoveExecutor moveExecutor
)
{
    private enum Section
    {
        General,
        Movement,
        DisplayAndDTR,
        Help
    }

    private static readonly DTRClickAction[] IdleClickActions =
    [
        DTRClickAction.None,
        DTRClickAction.ToggleMainWindow,
        DTRClickAction.TogglePause,
        DTRClickAction.StopMovement,
        DTRClickAction.ReloadNavmesh,
        DTRClickAction.MoveToFlag
    ];

    private static readonly DTRClickAction[] MovingClickActions =
    [
        DTRClickAction.None,
        DTRClickAction.ToggleMainWindow,
        DTRClickAction.TogglePause,
        DTRClickAction.StopMovement,
        DTRClickAction.ReloadNavmesh
    ];

    private Section         activeSection = Section.General;
    private NavCacheSummary cachedSummary;
    private long            nextCacheRefreshTick;
    private string          mountSearchText = string.Empty;

    public void Draw
    (
        Action onOpenDebug,
        Action onOpenEditor
    )
    {
        var config = configStore.Current;
        var loc    = new Localization(config.UILanguage);

        DrawTopStatusBar(loc);

        var scale         = ImGuiHelpers.GlobalScale;
        var sidebarWidth  = MathF.Min(CalculateSidebarWidth(loc, scale), ImGui.GetContentRegionAvail().X * 0.42f);
        var contentHeight = MathF.Max(1f, ImGui.GetContentRegionAvail().Y);

        using var table = ImRaii.Table("##MainLayout", 2, ImGuiTableFlags.None);

        if (!table)
            return;

        ImGui.TableSetupColumn("Sidebar", ImGuiTableColumnFlags.WidthFixed, sidebarWidth);
        ImGui.TableSetupColumn("Content", ImGuiTableColumnFlags.WidthStretch);

        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        DrawSidebar(loc, contentHeight, onOpenDebug, onOpenEditor);

        ImGui.TableSetColumnIndex(1);
        DrawContentArea(config, loc, contentHeight);
    }

    private void DrawTopStatusBar
    (
        Localization loc
    )
    {
        var scale       = ImGuiHelpers.GlobalScale;
        var territoryID = worldState.CurrentTerritoryID;
        var territory   = worldState.GetLuminaRow<TerritoryType>(territoryID);
        var zoneName    = territory?.PlaceName.ValueNullable?.Name.ToString();

        if (string.IsNullOrWhiteSpace(zoneName))
            zoneName = loc.UnknownZone;

        var groundProgress = dataLoader.GroundLoadProgress;
        var flightProgress = dataLoader.FlightLoadProgress;
        var moveState      = moveExecutor.GetState();

        var padX   = 12f * scale;
        var padY   = 8f  * scale;
        var availW = ImGui.GetContentRegionAvail().X;
        var draw   = ImGui.GetWindowDrawList();

        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);

        var startPos = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new(startPos.X + padX, startPos.Y + padY));
        ImGui.BeginGroup();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(zoneName);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{loc.ZoneLabel} ID: {territoryID}");

        ImGui.SameLine(0f, 10f * scale);

        var groundLabel = FormatStatusBadge(loc, loc.GroundLabel, dataLoader.IsGroundReady, groundProgress, out var groundColor);
        NavexTheme.DrawStatusPill(groundLabel, groundColor);

        ImGui.SameLine(0f, 6f * scale);

        var flightLabel = FormatStatusBadge(loc, loc.FlightLabel, dataLoader.IsFlightReady, flightProgress, out var flightColor);
        NavexTheme.DrawStatusPill(flightLabel, flightColor);

        if (moveState != NavigationMoveState.Idle)
        {
            ImGui.SameLine(0f, 6f * scale);
            var (moveLabel, moveColor) = moveState switch
            {
                NavigationMoveState.Paused   => (loc.Paused, NavexTheme.Warning),
                NavigationMoveState.Planning => (loc.Planning, NavexTheme.AccentHover),
                _                            => (loc.Moving, NavexTheme.Success)
            };
            NavexTheme.DrawStatusPill(moveLabel, moveColor);
        }

        DrawTopActionButtons(loc, moveState, startPos.X + availW - padX);

        ImGui.EndGroup();

        var rectMax = new Vector2
        (
            startPos.X               + availW,
            ImGui.GetItemRectMax().Y + padY
        );

        draw.ChannelsSetCurrent(0);
        draw.AddRectFilled(startPos, rectMax, ImGui.GetColorU32(NavexTheme.SidebarBg), 8f * scale);
        draw.AddRect(startPos, rectMax, ImGui.GetColorU32(NavexTheme.Border), 8f          * scale, ImDrawFlags.None, 1f);
        draw.ChannelsMerge();

        ImGui.SetCursorScreenPos
        (
            startPos with
            {
                Y = rectMax.Y
            }
        );
        ImGui.Dummy(new(0f, 3f * scale));
    }

    private void DrawTopActionButtons
    (
        Localization        loc,
        NavigationMoveState moveState,
        float               rightEdgeScreenX
    )
    {
        var scale     = ImGuiHelpers.GlobalScale;
        var spacing   = ImGui.GetStyle().ItemSpacing.X;
        var framePadX = ImGui.GetStyle().FramePadding.X * 2f;

        var reloadText = loc.ReloadAction;
        var totalWidth = ImGui.CalcTextSize(reloadText).X + framePadX;

        string? pauseText = null;
        string? stopText  = null;

        if (moveState != NavigationMoveState.Idle)
        {
            pauseText = moveState == NavigationMoveState.Paused ?
                            loc.ResumeAction :
                            loc.PauseAction;
            stopText   =  loc.StopAction;
            totalWidth += ImGui.CalcTextSize(pauseText).X + framePadX + spacing;
            totalWidth += ImGui.CalcTextSize(stopText).X  + framePadX + spacing;
        }

        var currentRightX = ImGui.GetItemRectMax().X;

        if (rightEdgeScreenX - currentRightX > totalWidth + (12f * scale))
        {
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new(rightEdgeScreenX - totalWidth, ImGui.GetCursorScreenPos().Y));
        }

        if (ImGui.Button($"{reloadText}##TopReload"))
            dataLoader.Reload(true);

        if (pauseText != null &&
            stopText  != null)
        {
            ImGui.SameLine();

            if (ImGui.Button($"{pauseText}##TopPause"))
                moveExecutor.MovementAllowed = !moveExecutor.MovementAllowed;

            ImGui.SameLine();

            if (NavexTheme.DrawDangerButton($"{stopText}##TopStop"))
                moveExecutor.Stop();
        }
    }

    private void DrawSidebar
    (
        Localization loc,
        float        height,
        Action       onOpenDebug,
        Action       onOpenEditor
    )
    {
        var       scale  = ImGuiHelpers.GlobalScale;
        using var bg     = ImRaii.PushColor(ImGuiCol.ChildBg, NavexTheme.SidebarBg);
        using var border = ImRaii.PushColor(ImGuiCol.Border,  NavexTheme.Border);
        using var round  = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 8f * scale);
        using var pad    = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(8f * scale, 10f * scale));

        if (ImGui.BeginChild("##Sidebar", new(0f, height), true))
        {
            if (NavexTheme.DrawNavButton("##nav_general", FontAwesomeIcon.SlidersH, loc.NavGeneral, activeSection == Section.General))
                activeSection = Section.General;

            if (NavexTheme.DrawNavButton("##nav_movement", FontAwesomeIcon.Route, loc.NavMovement, activeSection == Section.Movement))
                activeSection = Section.Movement;

            if (NavexTheme.DrawNavButton("##nav_display", FontAwesomeIcon.Eye, loc.NavDisplayAndDTR, activeSection == Section.DisplayAndDTR))
                activeSection = Section.DisplayAndDTR;

            if (NavexTheme.DrawNavButton("##nav_help", FontAwesomeIcon.QuestionCircle, loc.NavHelp, activeSection == Section.Help))
                activeSection = Section.Help;

            var itemSpacingY    = ImGui.GetStyle().ItemSpacing.Y;
            var navButtonHeight = 34f * scale;
            var footerHeight    = (navButtonHeight * 2f)          + ImGui.GetTextLineHeight() + (itemSpacingY * 5f) + (2f * scale);
            var remainY         = ImGui.GetContentRegionAvail().Y - footerHeight;

            if (remainY > 0f)
                ImGui.Dummy(new(0f, remainY));

            using (ImRaii.PushColor(ImGuiCol.Separator, NavexTheme.Divider))
                ImGui.Separator();

            ImGui.Spacing();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (6f * scale));

            using (ImRaii.PushColor(ImGuiCol.Text, NavexTheme.TextSecondary))
                ImGui.TextUnformatted(loc.DeveloperTools);

            if (NavexTheme.DrawNavButton("##nav_debug", FontAwesomeIcon.Terminal, loc.OpenDebugWindow, false))
                onOpenDebug();

            if (NavexTheme.DrawNavButton("##nav_editor", FontAwesomeIcon.DraftingCompass, loc.OpenEditorWindow, false))
                onOpenEditor();
        }

        ImGui.EndChild();
    }

    private void DrawContentArea
    (
        PluginConfig config,
        Localization loc,
        float        height
    )
    {
        if (ImGui.BeginChild("##SettingsContent", new(0f, height)))
        {
            switch (activeSection)
            {
                case Section.General:
                    DrawGeneralSection(config, loc);
                    break;

                case Section.Movement:
                    DrawMovementSection(config, loc);
                    break;

                case Section.DisplayAndDTR:
                    DrawDisplayAndDTRSection(config, loc);
                    break;

                case Section.Help:
                    DrawHelpSection(loc);
                    break;
            }
        }

        ImGui.EndChild();
    }

    private void DrawGeneralSection
    (
        PluginConfig config,
        Localization loc
    )
    {
        NavexTheme.DrawCard
        (
            loc.CardGeneral,
            () =>
            {
                var languageIndex = loc.LanguageIndex;
                ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);

                if (ImGui.Combo($"{loc.LanguageLabel}###UILanguage", ref languageIndex, Localization.LanguageNames, Localization.LanguageNames.Length))
                {
                    config.UILanguage = Localization.Languages[languageIndex];
                    configStore.Save();
                }

                ImGui.Spacing();
                DrawCheckbox(loc.AutoLoadNavmesh, config.AutoLoadNavmesh, value => config.AutoLoadNavmesh = value, loc.AutoLoadNavmeshHelp);
            }
        );

        RefreshCacheSummaryIfNeeded();

        NavexTheme.DrawCard
        (
            loc.CardCache,
            () =>
            {
                DrawSliderInt
                (
                    loc.CacheRetentionDays,
                    config.CacheRetentionDays,
                    value => config.CacheRetentionDays = value,
                    0,
                    90,
                    "%d",
                    loc.CacheRetentionDaysHelp
                );

                ImGui.Spacing();

                DrawSliderInt
                (
                    loc.CacheMaxSizeMegabytes,
                    config.CacheMaxSizeMegabytes,
                    value => config.CacheMaxSizeMegabytes = value,
                    0,
                    8192,
                    "%d",
                    loc.CacheMaxSizeMegabytesHelp
                );

                ImGui.Spacing();
                ImGui.TextUnformatted($"{loc.CacheSummary}: {cachedSummary.FileCount} · {FormatBytes(cachedSummary.TotalBytes)}");
                ImGui.Spacing();

                if (ImGui.Button($"{loc.OpenCacheFolder}##OpenCache"))
                    OpenDirectory(cacheStore.CacheDirectory);

                ImGui.SameLine();

                if (ImGui.Button($"{loc.ClearExpiredCache}##PruneCache"))
                {
                    cacheStore.RemoveExpired();
                    nextCacheRefreshTick = 0;
                    RefreshCacheSummaryIfNeeded();
                }
            }
        );
    }

    private void DrawMovementSection
    (
        PluginConfig config,
        Localization loc
    )
    {
        NavexTheme.DrawCard
        (
            loc.CardMovementControl,
            () =>
            {
                DrawCheckbox(loc.CancelMoveOnUserInput, config.CancelMoveOnUserInput, value => config.CancelMoveOnUserInput = value, loc.CancelMoveOnUserInputHelp);
                ImGui.Spacing();
                DrawSliderFloat(loc.PathTolerance, config.PathTolerance, value => config.PathTolerance = value, 0.01f, 1f, "%.2f", loc.PathToleranceHelp);
            }
        );

        NavexTheme.DrawCard
        (
            loc.CardAutoMount,
            () =>
            {
                DrawCheckbox
                (
                    loc.AutoMountOnManualMove,
                    config.AutoMountOnManualMove,
                    value => config.AutoMountOnManualMove = value,
                    loc.AutoMountOnManualMoveHelp
                );

                if (config.AutoMountOnManualMove)
                {
                    ImGui.Spacing();
                    using var indent = ImRaii.PushIndent();
                    DrawMountSelector(config, loc);
                }
            }
        );

        NavexTheme.DrawCard
        (
            loc.CardStuckRecovery,
            () =>
            {
                DrawCheckbox(loc.HandlePlayerStuck, config.HandlePlayerStuck, value => config.HandlePlayerStuck = value, loc.HandlePlayerStuckHelp);

                if (config.HandlePlayerStuck)
                {
                    ImGui.Spacing();
                    using var indent = ImRaii.PushIndent();
                    DrawSliderFloat
                    (
                        loc.UnstuckDetectionSeconds,
                        config.UnstuckDetectionSeconds,
                        value => config.UnstuckDetectionSeconds = value,
                        0.5f,
                        10f,
                        "%.1f",
                        loc.UnstuckDetectionSecondsHelp
                    );
                }
            }
        );
    }

    private void DrawDisplayAndDTRSection
    (
        PluginConfig config,
        Localization loc
    )
    {
        NavexTheme.DrawCard
        (
            loc.CardPathOverlay,
            () =>
            {
                DrawCheckbox(loc.ShowWaypoints, config.ShowWaypoints, value => config.ShowWaypoints = value, loc.ShowWaypointsHelp);

                if (config.ShowWaypoints)
                {
                    ImGui.Spacing();
                    using var indent = ImRaii.PushIndent();
                    DrawCheckbox
                    (
                        loc.ColorWaypointsByAction,
                        config.ColorWaypointsByAction,
                        value => config.ColorWaypointsByAction = value,
                        loc.ColorWaypointsByActionHelp
                    );
                    DrawCheckbox(loc.ShowWaypointNodes, config.ShowWaypointNodes, value => config.ShowWaypointNodes = value);
                    DrawSliderFloat
                    (
                        loc.WaypointLineThickness,
                        config.WaypointLineThickness,
                        value => config.WaypointLineThickness = value,
                        1f,
                        6f,
                        "%.1f"
                    );
                }

                ImGui.Spacing();
                DrawCheckbox
                    (loc.RenderWhenGameUIHidden, config.RenderWhenGameUIHidden, value => config.RenderWhenGameUIHidden = value, loc.RenderWhenGameUIHiddenHelp);
            }
        );

        NavexTheme.DrawCard
        (
            loc.CardDTR,
            () =>
            {
                DrawCheckbox(loc.EnableDTR, config.EnableDTR, value => config.EnableDTR = value, loc.EnableDTRHelp);

                if (config.EnableDTR)
                {
                    ImGui.Spacing();
                    using var indent = ImRaii.PushIndent();
                    DrawCheckbox(loc.ShowDTRPrefix, config.ShowDTRPrefix, value => config.ShowDTRPrefix = value);
                    ImGui.Spacing();
                    DrawDTRClickCombo(loc, loc.DTRIdleLeftClick,    config.DTRIdleLeftClick,    IdleClickActions,   value => config.DTRIdleLeftClick    = value);
                    DrawDTRClickCombo(loc, loc.DTRIdleRightClick,   config.DTRIdleRightClick,   IdleClickActions,   value => config.DTRIdleRightClick   = value);
                    DrawDTRClickCombo(loc, loc.DTRMovingLeftClick,  config.DTRMovingLeftClick,  MovingClickActions, value => config.DTRMovingLeftClick  = value);
                    DrawDTRClickCombo(loc, loc.DTRMovingRightClick, config.DTRMovingRightClick, MovingClickActions, value => config.DTRMovingRightClick = value);
                }
            }
        );
    }

    private static void DrawHelpSection
    (
        Localization loc
    ) =>
        NavexTheme.DrawCard
        (
            loc.CardCommands,
            () =>
            {
                var lines = loc.CommandHelp.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                for (var i = 0; i < lines.Length; ++i)
                {
                    var line = lines[i];

                    if (line.StartsWith('/'))
                    {
                        var commandToken = ExtractPrimaryCommand(line);

                        if (ImGui.SmallButton($"{loc.CopyAction}##cmd{i}"))
                            ImGui.SetClipboardText(commandToken);

                        ImGui.SameLine();
                        ImGui.TextWrapped(line);
                    }
                    else
                    {
                        ImGui.Spacing();
                        NavexTheme.DrawHelpText(line);
                    }
                }
            }
        );

    private void DrawCheckbox
    (
        string       label,
        bool         currentValue,
        Action<bool> setter,
        string?      help = null
    )
    {
        var value = currentValue;

        if (ImGui.Checkbox(label, ref value))
        {
            setter(value);
            configStore.Save();
        }

        NavexTheme.DrawHelpText(help);
    }

    private void DrawSliderFloat
    (
        string        label,
        float         currentValue,
        Action<float> setter,
        float         min,
        float         max,
        string        format,
        string?       help = null
    )
    {
        var value = currentValue;
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);

        if (ImGui.SliderFloat(label, ref value, min, max, format))
            setter(value);

        if (ImGui.IsItemDeactivatedAfterEdit())
            configStore.Save();

        NavexTheme.DrawHelpText(help);
    }

    private void DrawSliderInt
    (
        string      label,
        int         currentValue,
        Action<int> setter,
        int         min,
        int         max,
        string      format,
        string?     help = null
    )
    {
        var value = currentValue;
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);

        if (ImGui.SliderInt(label, ref value, min, max, format))
            setter(value);

        if (ImGui.IsItemDeactivatedAfterEdit())
            configStore.Save();

        NavexTheme.DrawHelpText(help);
    }

    private void DrawMountSelector
    (
        PluginConfig config,
        Localization loc
    )
    {
        var currentID   = config.PreferredMountID;
        var previewText = FormatMountPreview(currentID, loc);
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);

        using (var combo = ImRaii.Combo(loc.PreferredMount, previewText))
        {
            if (combo)
            {
                ImGui.SetNextItemWidth(-1f);
                ImGui.InputTextWithHint("##MountSearch", loc.MountSearchHint, ref mountSearchText, 64);
                ImGui.Separator();

                var hasFilter = !string.IsNullOrWhiteSpace(mountSearchText);

                if (!hasFilter ||
                    loc.RandomMount.Contains(mountSearchText, StringComparison.OrdinalIgnoreCase))
                {
                    var randomSelected = currentID == 0;

                    if (ImGui.Selectable($"{loc.RandomMount}##mount_random", randomSelected) &&
                        !randomSelected)
                    {
                        config.PreferredMountID = 0;
                        configStore.Save();
                    }
                }

                var sheet = worldState.GetLuminaSheet<Mount>();

                if (sheet != null)
                {
                    foreach (var row in sheet)
                    {
                        if (row.RowId == 0 ||
                            !gameControl.IsMountUnlocked(row.RowId))
                            continue;

                        var name = row.Singular.ToString();

                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        if (hasFilter                                                           &&
                            !name.Contains(mountSearchText, StringComparison.OrdinalIgnoreCase) &&
                            !row.RowId.ToString().Contains(mountSearchText, StringComparison.Ordinal))
                            continue;

                        var selected = currentID == row.RowId;

                        if (ImGui.Selectable($"{name}##mount_{row.RowId}", selected) &&
                            !selected)
                        {
                            config.PreferredMountID = row.RowId;
                            configStore.Save();
                        }
                    }
                }
            }
        }

        NavexTheme.DrawHelpText(loc.PreferredMountHelp);
    }

    private string FormatMountPreview
    (
        uint         mountID,
        Localization loc
    )
    {
        if (mountID == 0)
            return loc.RandomMount;

        var name = worldState.GetLuminaRow<Mount>(mountID)?.Singular.ToString();
        return string.IsNullOrWhiteSpace(name) ?
                   $"#{mountID}" :
                   name;
    }

    private void DrawDTRClickCombo
    (
        Localization           loc,
        string                 label,
        DTRClickAction         current,
        DTRClickAction[]       options,
        Action<DTRClickAction> setter
    )
    {
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);

        using var combo = ImRaii.Combo(label, loc.FormatDTRClickAction(current));

        if (!combo)
            return;

        foreach (var candidate in options)
        {
            var selected = candidate == current;

            if (ImGui.Selectable(loc.FormatDTRClickAction(candidate), selected) &&
                !selected)
            {
                setter(candidate);
                configStore.Save();
            }
        }
    }

    private void RefreshCacheSummaryIfNeeded()
    {
        var now = Environment.TickCount64;

        if (now < nextCacheRefreshTick)
            return;

        cachedSummary        = cacheStore.GetSummary();
        nextCacheRefreshTick = now + 3000;
    }

    private static float CalculateSidebarWidth
    (
        Localization loc,
        float        scale
    )
    {
        var maxNavLabelWidth = 0f;
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.NavGeneral).X);
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.NavMovement).X);
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.NavDisplayAndDTR).X);
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.NavHelp).X);
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.OpenDebugWindow).X);
        maxNavLabelWidth = MathF.Max(maxNavLabelWidth, ImGui.CalcTextSize(loc.OpenEditorWindow).X);

        var navContentWidth    = maxNavLabelWidth                               + (46f * scale);
        var headerContentWidth = ImGui.CalcTextSize(loc.DeveloperTools).X       + (12f * scale);
        var desiredWidth       = MathF.Max(navContentWidth, headerContentWidth) + (18f * scale);

        return MathF.Max(152f * scale, MathF.Ceiling(desiredWidth));
    }

    private static string FormatStatusBadge
    (
        Localization loc,
        string       prefix,
        bool         ready,
        float        progress,
        out Vector4  color
    )
    {
        if (progress >= 0f)
        {
            color = NavexTheme.Warning;
            return $"{prefix} {progress * 100f:f0}%";
        }

        if (ready)
        {
            color = NavexTheme.Success;
            return $"{prefix} {loc.Ready}";
        }

        color = NavexTheme.TextSecondary;
        return $"{prefix} {loc.NotReady}";
    }

    private static string ExtractPrimaryCommand
    (
        string line
    )
    {
        var colonIdx = line.IndexOfAny(['：', ':']);
        var prefix = colonIdx > 0 ?
                         line[..colonIdx] :
                         line;
        var orIdx = prefix.IndexOf('或');

        if (orIdx > 0)
            prefix = prefix[..orIdx];

        return prefix.Trim();
    }

    private static string FormatBytes
    (
        long bytes
    ) => bytes switch
    {
        < 1024L         => $"{bytes} B",
        < 1024L * 1024L => $"{bytes / 1024d:f1} KB",
        _               => $"{bytes / (1024d * 1024d):f1} MB"
    };

    private static void OpenDirectory
    (
        DirectoryInfo directory
    )
    {
        try
        {
            directory.Create();
            Process.Start
            (
                new ProcessStartInfo(directory.FullName)
                {
                    UseShellExecute = true
                }
            );
        }
        catch
        {
            // ignored
        }
    }
}
