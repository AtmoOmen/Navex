using System.Globalization;
using System.Text;

namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public float LeafCellSize { get; init; } = 0.5f;

    public float LeafCellHeight { get; init; } = 0.5f;

    public float VerticalPadding { get; init; } = 4f;

    public int CustomizationVersion { get; init; }

    public string ComputeBuildSignature()
    {
        var sb = new StringBuilder(128);
        sb.Append(nameof(LeafCellSize)).Append('=').Append(LeafCellSize.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(LeafCellHeight)).Append('=').Append(LeafCellHeight.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(VerticalPadding)).Append('=').Append(VerticalPadding.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return sb.ToString();
    }
}
