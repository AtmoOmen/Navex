using Navex.Core.Build.Flight;

namespace Navex.Core.Data;

public sealed class FlightNavData
(
    NavDataMetadata metadata,
    VoxelMap        volume
)
{
    public NavDataMetadata Metadata { get; } = metadata;

    public VoxelMap Volume { get; } = volume;

    public void Release() =>
        Volume.ReleaseRetainedState();
}
