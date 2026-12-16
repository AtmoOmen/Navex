namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public int CustomizationVersion { get; init; }

    public static string ComputeBuildSignature() =>
        "v=2;r=0.45;h=1.55;";
}
