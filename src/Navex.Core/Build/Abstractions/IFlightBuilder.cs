using Navex.Core.Data;

namespace Navex.Core.Build.Abstractions;

public interface IFlightBuilder
{
    FlightNavData Build
    (
        string                  cacheKey,
        BuildScene              scene,
        FlightBuildOptions      options,
        IBuildProgressReporter? progress = null,
        CancellationToken       cancel   = default
    );
}
