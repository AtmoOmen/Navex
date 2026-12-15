using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Navex.Core.Logging;

namespace Navex.Hosting;

public sealed class DalamudNavigationLogger
(
    IPluginLog              log,
    IChatGui                chatGui,
    IDalamudPluginInterface pluginInterface
)
    : INavigationLogger
{
    public void Log
    (
        NavigationLogLevel level,
        string             message
    )
    {
        switch (level)
        {
            case NavigationLogLevel.Debug:
                log.Debug(message);
                break;
            case NavigationLogLevel.Information:
                log.Information(message);
                break;
            case NavigationLogLevel.Warning:
                log.Warning(message);
                break;
            case NavigationLogLevel.Error:
                log.Error(message);
                break;
        }
    }

    public void LogAndChatError
    (
        Exception ex,
        string    message
    )
    {
        chatGui.Print($"[{pluginInterface.Manifest.Name}] {message}");
        log.Error(ex, message);
    }
}
