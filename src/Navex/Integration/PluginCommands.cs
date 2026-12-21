using System.Globalization;
using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Plugin.Services;
using Navex.Core.Navigation.Enums;
using Navex.Game;
using Navex.Hosting;
using Navex.Runtime;
using Navex.UI;

namespace Navex.Integration;

internal sealed class PluginCommands
(
    ICommandManager        commandManager,
    IChatGui               chatGui,
    PluginConfigStore      configStore,
    NavDataLoader          dataLoader,
    NavigationService      navigationService,
    NavigationMoveExecutor moveExecutor,
    WindowHost             windowHost,
    GameWorldState         worldState,
    IPluginLog             log
)
    : IPluginLifecycle
{
    private const string TOLERANCE_PREFIX = "tol=";

    private CommandInfo? commandInfo;
    private CommandInfo? aliasCommandInfo;

    public void Start()
    {
        var help = new Localization(configStore.Current.UILanguage).CommandHelp;
        commandInfo = new(OnCommand)
        {
            HelpMessage = help,
            ShowInHelp  = true
        };
        aliasCommandInfo = new(OnCommand)
        {
            HelpMessage = help,
            ShowInHelp  = false
        };

        commandManager.AddHandler("/nx",    commandInfo);
        commandManager.AddHandler("/navex", aliasCommandInfo);
        configStore.Changed += OnConfigChanged;
    }

    public void Stop()
    {
        configStore.Changed -= OnConfigChanged;
        commandManager.RemoveHandler("/nx");
        commandManager.RemoveHandler("/navex");
    }

    private void OnConfigChanged
    (
        PluginConfig config
    )
    {
        if (commandInfo      == null ||
            aliasCommandInfo == null)
            return;

        var help = new Localization(config.UILanguage).CommandHelp;
        commandInfo.HelpMessage      = help;
        aliasCommandInfo.HelpMessage = help;
    }

    private void OnCommand
    (
        string command,
        string arguments
    )
    {
        log.Debug($"命令: '{command}'，参数: '{arguments}'");

        if (string.IsNullOrWhiteSpace(arguments))
        {
            windowHost.IsOpen ^= true;
            return;
        }

        var args = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (args.Length == 0)
            return;

        var loc = new Localization(configStore.Current.UILanguage);

        switch (args[0].ToLowerInvariant())
        {
            case "debug":
                windowHost.IsDebugOpen ^= true;
                break;
            case "editor":
                windowHost.IsEditorOpen ^= true;
                break;
            case "help":
                HandleHelp(args, loc);
                break;
            case "mesh":
                HandleMesh(args, loc);
                break;
            case "move":
                HandleMove(args, loc);
                break;
            default:
                chatGui.PrintError($"[Navex] {loc.CommandUnknown}");
                break;
        }
    }

    private void HandleHelp
    (
        string[]     args,
        Localization loc
    )
    {
        if (args.Length != 1)
        {
            chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
            return;
        }

        chatGui.Print(loc.CommandHelp);
    }

    private void HandleMesh
    (
        string[]     args,
        Localization loc
    )
    {
        if (args.Length != 2)
        {
            chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
            return;
        }

        switch (args[1].ToLowerInvariant())
        {
            case "reload":
                dataLoader.Reload(true);
                break;
            case "rebuild":
                dataLoader.Reload(false);
                break;
            default:
                chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                break;
        }
    }

    private void HandleMove
    (
        string[]     args,
        Localization loc
    )
    {
        if (args.Length < 2)
        {
            chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
            return;
        }

        var sub = args[1].ToLowerInvariant();

        switch (sub)
        {
            case "stop":
                if (args.Length != 2)
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                moveExecutor.Stop();
                return;

            case "pause":
                if (args.Length != 2)
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                moveExecutor.MovementAllowed = false;
                return;

            case "resume":
                if (args.Length != 2)
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                moveExecutor.MovementAllowed = true;
                return;

            case "flag":
                if (!TryParseMoveOptions(args.AsSpan(2), out var flagMode, out var flagTolerance))
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                ExecuteMoveToFlag(flagMode, flagTolerance, loc);
                return;

            case "target":
                if (!TryParseMoveOptions(args.AsSpan(2), out var targetMode, out var targetTolerance))
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                if (worldState.Target is not { } target)
                {
                    chatGui.PrintError($"[Navex] {loc.CommandNoTarget}");
                    return;
                }

                ExecuteMoveToPosition(target.Position, targetMode, targetTolerance, loc);
                return;

            case "focus":
                if (!TryParseMoveOptions(args.AsSpan(2), out var focusMode, out var focusTolerance))
                {
                    chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
                    return;
                }

                if (worldState.FocusTarget is not { } focusTarget)
                {
                    chatGui.PrintError($"[Navex] {loc.CommandNoFocusTarget}");
                    return;
                }

                ExecuteMoveToPosition(focusTarget.Position, focusMode, focusTolerance, loc);
                return;
        }

        if (args.Length < 4                    ||
            !TryParseFloat(args[1], out var x) ||
            !TryParseFloat(args[2], out var y) ||
            !TryParseFloat(args[3], out var z) ||
            !TryParseMoveOptions(args.AsSpan(4), out var mode, out var tolerance))
        {
            chatGui.PrintError($"[Navex] {loc.CommandInvalidArguments}");
            return;
        }

        ExecuteMoveToPosition(new(x, y, z), mode, tolerance, loc);
    }

    private void ExecuteMoveToPosition
    (
        Vector3            destination,
        NavigationPlanMode mode,
        float              tolerance,
        Localization       loc
    )
    {
        var isReady = mode switch
        {
            NavigationPlanMode.Ground => dataLoader.IsGroundReady,
            NavigationPlanMode.Flight => dataLoader.IsFlightReady,
            _                         => dataLoader.IsGroundReady || dataLoader.IsFlightReady
        };

        if (!isReady)
        {
            chatGui.PrintError($"[Navex] {loc.CommandNavmeshNotReady}");
            return;
        }

        moveExecutor.MoveTo(destination, mode, tolerance);
    }

    private void ExecuteMoveToFlag
    (
        NavigationPlanMode mode,
        float              tolerance,
        Localization       loc
    )
    {
        var status = navigationService.TryResolveFlagPoint(out var destination, mode);

        switch (status)
        {
            case NavigationService.FlagResolveStatus.Success:
                moveExecutor.MoveTo(destination, mode, tolerance);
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

    private static bool TryParseMoveOptions
    (
        ReadOnlySpan<string>   tokens,
        out NavigationPlanMode mode,
        out float              tolerance
    )
    {
        mode      = NavigationPlanMode.Hybrid;
        tolerance = 0f;

        var hasMode      = false;
        var hasTolerance = false;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.ToLowerInvariant();

            NavigationPlanMode? parsedMode = token switch
            {
                "hybrid" => NavigationPlanMode.Hybrid,
                "ground" => NavigationPlanMode.Ground,
                "flight" => NavigationPlanMode.Flight,
                _        => null
            };

            if (parsedMode is { } resolvedMode)
            {
                if (hasMode)
                    return false;

                mode    = resolvedMode;
                hasMode = true;
                continue;
            }

            if (token.StartsWith(TOLERANCE_PREFIX, StringComparison.Ordinal))
            {
                if (hasTolerance)
                    return false;

                var valuePart = token[TOLERANCE_PREFIX.Length..];
                if (!TryParseFloat(valuePart, out var parsed) ||
                    parsed < 0f)
                    return false;

                tolerance    = parsed;
                hasTolerance = true;
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool TryParseFloat
    (
        string    text,
        out float value
    ) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        float.IsFinite(value);
}
