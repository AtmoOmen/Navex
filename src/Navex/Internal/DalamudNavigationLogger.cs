using Dalamud.Plugin.Services;
using Navex.Core.Logging;

namespace Navex.Internal;

public sealed class DalamudNavigationLogger : INavigationLogger
{
    public static DalamudNavigationLogger Instance { get; } = new();

    public void Log
    (
        NavigationLogLevel level,
        string             message
    )
    {
        switch (level)
        {
            case NavigationLogLevel.Debug:
                Service.Log.Debug(message);
                break;
            case NavigationLogLevel.Information:
                Service.Log.Information(message);
                break;
            case NavigationLogLevel.Warning:
                Service.Log.Warning(message);
                break;
            case NavigationLogLevel.Error:
                Service.Log.Error(message);
                break;
        }
    }
}
