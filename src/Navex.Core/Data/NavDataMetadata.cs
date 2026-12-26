namespace Navex.Core.Data;

public sealed record NavDataMetadata
(
    string CacheKey,
    int    FormatVersion,
    int    SceneVersion,
    int    CustomizationVersion,
    string BuildSignature
);
