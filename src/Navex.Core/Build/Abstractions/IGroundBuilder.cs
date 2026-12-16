using Navex.Core.Data;

namespace Navex.Core.Build.Abstractions;

public interface IGroundBuilder
{
    GroundNavData Build
    (
        string                  cacheKey,
        BuildScene              scene,
        GroundBuildOptions      options,
        IBuildProgressReporter? progress = null,
        CancellationToken       cancel   = default
    );
}
