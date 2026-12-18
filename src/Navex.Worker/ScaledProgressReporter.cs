using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Worker;

namespace Navex.Worker;

internal sealed class ScaledProgressReporter
(
    Action<BuildTargetKind, double> onReport,
    BuildTargetKind                 stage,
    double                          startProgress,
    double                          spanProgress
) : IBuildProgressReporter
{
    public void Report
    (
        double progress
    )
    {
        var clamped = Math.Clamp(progress, 0d, 1d);
        onReport(stage, startProgress + (clamped * spanProgress));
    }
}
