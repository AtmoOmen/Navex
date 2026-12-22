using Navex.Core.Data.Ground;

namespace Navex.Core.Codec;

public sealed record GroundZoneManifest
(
    string                           CacheKey,
    string                           ShardKey,
    int                              FormatVersion,
    int                              CustomizationVersion,
    string                           BuildSignature,
    IReadOnlyList<GroundZoneTileRef> Tiles,
    DiveLayerData                    DiveLayer
);
