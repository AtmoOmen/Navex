using Navex.Core.Build.Abstractions;

namespace Navex.Core.Build.Worker;

public sealed record WorkerBuildManifest
(
    string                    ScenePath,
    string                    CacheKey,
    BuildTargetKind           Target,
    string?                   GroundOutputPath,
    string?                   FlightOutputPath,
    GroundBuildOptions?       GroundOptions,
    FlightBuildOptions?       FlightOptions,
    WorkerGroundTileTarget[]? GroundTileTargets = null
);
