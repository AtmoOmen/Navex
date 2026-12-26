using Navex.Core.Data;

namespace Navex.Core.Codec;

public sealed record FlightCacheHeader
(
    string      CacheKey,
    int         FormatVersion,
    int         SceneVersion,
    int         CustomizationVersion,
    string      BuildSignature,
    ContentHash SceneHash
);
