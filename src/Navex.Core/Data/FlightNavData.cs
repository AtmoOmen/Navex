using Navex.Core.Data.Flight;

namespace Navex.Core.Data;

public sealed class FlightNavData
(
    NavDataMetadata metadata,
    FlightVolume    volume,
    FlightGraph     graph,
    ContentHash     sceneHash = default
)
{
    public NavDataMetadata Metadata { get; } = metadata;

    public FlightVolume Volume { get; } = volume;

    public FlightGraph Graph { get; } = graph;

    public ContentHash SceneHash { get; } = sceneHash;
}
