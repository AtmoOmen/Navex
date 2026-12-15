using System.Globalization;
using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Plugin.Services;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement;
using Navex.Navigation;
using Navex.UI;

namespace Navex.Integration;

internal sealed class PluginCommands
(
    ICommandManager     commandManager,
    PluginConfigStore   configStore,
    NavmeshLoadPipeline loadPipeline,
    AsyncMoveRequest    asyncMove,
    WindowHost          windowHost,
    GameWorldState      worldState,
    IPluginLog          log
)
    : IPluginLifecycle
{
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

        switch (args[0])
        {
            case "reload":
                loadPipeline.Reload(true);
                break;
            case "rebuild":
                loadPipeline.Reload(false);
                break;
            case "moveto":
                MoveToCommand(args, false, false);
                break;
            case "movedir":
                if (args.Length > 3)
                    MoveToCommand(args, true, false);
                break;
            case "movetarget":
                if (worldState.Target is { } moveTarget)
                    asyncMove.MoveTo(moveTarget.Position, false);
                break;
            case "moveflag":
                asyncMove.MoveToFlag(false);
                break;
            case "flyto":
                MoveToCommand(args, false, true);
                break;
            case "flydir":
                if (args.Length > 3)
                    MoveToCommand(args, true, true);
                break;
            case "flytarget":
                if (worldState.Target is { } flyTarget)
                    asyncMove.MoveTo(flyTarget.Position, true);
                break;
            case "flyflag":
                asyncMove.MoveToFlag(true);
                break;
            case "stop":
                asyncMove.Stop();
                break;
            case "aligncamera":
                if (args.Length == 1)
                    configStore.Current.AlignCameraToMovement ^= true;
                else
                    AlignCameraCommand(args[1]);
                configStore.Save();
                break;
            case "dtr":
                configStore.Current.EnableDTR ^= true;
                configStore.Save();
                break;
        }
    }

    private void MoveToCommand
    (
        string[] args,
        bool     relativeToPlayer,
        bool     fly
    )
    {
        if (args.Length < 4)
            return;

        var originActor = relativeToPlayer ?
                              worldState.LocalPlayer :
                              null;
        var origin = originActor?.Position ?? default;
        var offset = new Vector3
        (
            float.Parse(args[1], CultureInfo.InvariantCulture),
            float.Parse(args[2], CultureInfo.InvariantCulture),
            float.Parse(args[3], CultureInfo.InvariantCulture)
        );
        asyncMove.MoveTo(origin + offset, fly);
    }

    private void AlignCameraCommand
    (
        string argument
    )
    {
        var normalized = argument.ToLowerInvariant();
        configStore.Current.AlignCameraToMovement = normalized switch
        {
            "true" or "yes" or "enable"  => true,
            "false" or "no" or "disable" => false,
            _                            => configStore.Current.AlignCameraToMovement
        };
    }
}
