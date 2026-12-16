namespace Navex.Core.Codec;

public sealed record NavCodecReadResult<TData>
(
    TData    Data,
    long     CompressedBytes,
    long     UncompressedBytes,
    TimeSpan Duration
);
