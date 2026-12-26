using System.Buffers.Binary;

namespace Navex.Core.Data;

public readonly record struct ContentHash
(
    ulong Low,
    ulong High
) : IComparable<ContentHash>
{
    public static ContentHash Empty => default;

    public static ContentHash FromSha256
    (
        ReadOnlySpan<byte> digest
    )
    {
        if (digest.Length < BYTE_LENGTH)
            throw new ArgumentException($"哈希字节长度不足，需要至少 {BYTE_LENGTH} 字节。", nameof(digest));

        var low  = BinaryPrimitives.ReadUInt64LittleEndian(digest[..sizeof(ulong)]);
        var high = BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(sizeof(ulong), sizeof(ulong)));
        return new(low, high);
    }

    public int CompareTo
    (
        ContentHash other
    )
    {
        var lowCmp = Low.CompareTo(other.Low);
        return lowCmp != 0 ?
                   lowCmp :
                   High.CompareTo(other.High);
    }

    public void Write
    (
        BinaryWriter writer
    )
    {
        writer.Write(Low);
        writer.Write(High);
    }

    public static ContentHash Read
    (
        BinaryReader reader
    ) =>
        new(reader.ReadUInt64(), reader.ReadUInt64());

    public void Write
    (
        Span<byte> destination
    )
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination[..sizeof(ulong)],                    Low);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(sizeof(ulong), sizeof(ulong)), High);
    }

    public static ContentHash Read
    (
        ReadOnlySpan<byte> source
    ) =>
        new
        (
            BinaryPrimitives.ReadUInt64LittleEndian(source[..sizeof(ulong)]),
            BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(sizeof(ulong), sizeof(ulong)))
        );

    public string ToHexString()
    {
        Span<byte> bytes = stackalloc byte[BYTE_LENGTH];
        Write(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    #region 常量

    public const int BYTE_LENGTH = sizeof(ulong) * 2;

    #endregion
}
