using Navex.Core.Logging;

namespace Navex.Worker;

internal sealed class ConsoleNavigationLogger : INavigationLogger
{
    public void Log
    (
        NavigationLogLevel level,
        string             message
    ) =>
        Console.Error.WriteLine(message);
}
