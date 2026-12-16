using Navex.Core.Build.Abstractions;

namespace Navex.Worker;

internal sealed class ScaledProgressReporter
(
    Action<double> onReport,
    double         startProgress,
    double         spanProgress
) : IBuildProgressReporter
{
    public void Report
    (
        double progress
    )
    {
        var clamped = Math.Clamp(progress, 0d, 1d);
        onReport(startProgress + (clamped * spanProgress));
    }
}
