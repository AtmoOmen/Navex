using Navex.Core.Build.Abstractions;
using Navex.Core.Codec;
using Navex.Core.Data;

namespace Navex.Core.Build.Flight;

public sealed class FlightNavBuilder : IFlightBuilder
{
    public FlightNavData Build
    (
        string                  cacheKey,
        BuildScene              scene,
        FlightBuildOptions      options,
        IBuildProgressReporter? progress = null,
        CancellationToken       cancel   = default
    )
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(options);

        progress?.Report(0d);
        var volume = FlightVoxelizer.Build(scene, progress, cancel);
        var graph  = FlightGraphBuilder.Build(volume, progress, cancel);

        var metadata = new NavDataMetadata
        (
            cacheKey,
            FlightNavCodec.FORMAT_VERSION,
            options.CustomizationVersion,
            FlightBuildOptions.ComputeBuildSignature()
        );

        return new(metadata, volume, graph);
    }
}
