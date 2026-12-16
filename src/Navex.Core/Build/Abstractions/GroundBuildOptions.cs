namespace Navex.Core.Build.Abstractions;

public sealed record GroundBuildOptions
{
    public bool GenerateUpwardJumpLinks { get; init; } = true;

    public bool GenerateClimbDownLinks { get; init; } = true;

    public bool GenerateEdgeJumpLinks { get; init; }

    public int CustomizationVersion { get; init; }

    public string ComputeBuildSignature()
    {
        var up = GenerateUpwardJumpLinks ?
                     '1' :
                     '0';
        var down = GenerateClimbDownLinks ?
                       '1' :
                       '0';
        var edge = GenerateEdgeJumpLinks ?
                       '1' :
                       '0';
        return $"v=2;up={up};down={down};edge={edge};";
    }
}
