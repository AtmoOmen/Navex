using Navex.Core.Data.Ground;

namespace Navex.Core.Storage;

public sealed record GroundZoneManifest
(
    string                           CacheKey,
    string                           ShardKey,
    int                              FormatVersion,
    int                              SceneVersion,
    int                              CustomizationVersion,
    string                           BuildSignature,
    IReadOnlyList<GroundZoneTileRef> Tiles,
    DiveLayerData                    DiveLayer
);
