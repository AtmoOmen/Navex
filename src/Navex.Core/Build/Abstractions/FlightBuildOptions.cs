namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public int CustomizationVersion { get; init; }

    public static string ComputeBuildSignature() =>
        "v=3;r=0.50;cy=1.01;";
}
