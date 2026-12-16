using System.Globalization;
using System.Text;

namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public float LeafCellSize { get; init; } = 0.5f;

    public float LeafCellHeight { get; init; } = 0.5f;

    public float VerticalPadding { get; init; } = 4f;

    public float ClearanceRadius { get; init; } = 0.45f;

    public float ClearanceHeight { get; init; } = 1.55f;

    public int CustomizationVersion { get; init; }

    public string ComputeBuildSignature()
    {
        var sb = new StringBuilder(192);
        sb.Append(nameof(LeafCellSize)).Append('=').Append(LeafCellSize.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(LeafCellHeight)).Append('=').Append(LeafCellHeight.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(VerticalPadding)).Append('=').Append(VerticalPadding.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(ClearanceRadius)).Append('=').Append(ClearanceRadius.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        sb.Append(nameof(ClearanceHeight)).Append('=').Append(ClearanceHeight.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return sb.ToString();
    }
}
