namespace Navex.Core.Data;

public sealed record NavDataMetadata
(
    string CacheKey,
    int    FormatVersion,
    int    CustomizationVersion,
    string BuildSignature
);
