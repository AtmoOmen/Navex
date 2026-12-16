using System.Globalization;
using System.Text;
using DotRecast.Recast;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.World;

namespace Navex.Core.Build.Abstractions;

public sealed record GroundBuildOptions
{
    public float CellSize { get; init; } = 0.25f;

    public float CellHeight { get; init; } = 0.25f;

    public float TileWorldSize { get; init; } = 64f;

    public float AgentRadius { get; init; } = WorldCharacterPhysics.DEFAULT_AGENT_RADIUS;

    public float AgentHeight { get; init; } = WorldCharacterPhysics.DEFAULT_AGENT_HEIGHT;

    public float AgentMaxClimb { get; init; } = WorldCharacterPhysics.DEFAULT_AGENT_MAX_CLIMB;

    public float AgentMaxSlopeDeg { get; init; } = WorldCharacterPhysics.DEFAULT_AGENT_MAX_SLOPE_DEG;

    public NavmeshFilter Filtering { get; init; } =
        NavmeshFilter.LowHangingObstacles | NavmeshFilter.WalkableLowHeightSpans;

    public float RegionMinSize { get; init; } = 8f;

    public float RegionMergeSize { get; init; } = 20f;

    public RcPartition Partitioning { get; init; } = RcPartition.WATERSHED;

    public float PolyMaxEdgeLen { get; init; } = 12f;

    public float PolyMaxSimplificationError { get; init; } = 1.5f;

    public int PolyMaxVerts { get; init; } = 6;

    public float DetailSampleDist { get; init; } = 6f;

    public float DetailMaxSampleError { get; init; } = 1f;

    public bool FastBuild { get; init; }

    public bool GenerateUpwardJumpLinks { get; init; } = true;

    public bool GenerateClimbDownLinks { get; init; } = true;

    public bool GenerateEdgeJumpLinks { get; init; }

    public float MaxUpwardJumpHeight { get; init; } = WorldCharacterPhysics.JUMP_HEIGHT;

    public float ClimbDownMinHeight { get; init; } = 0.6f;

    public float ClimbDownMaxHeight { get; init; } = 3.6f;

    public float EdgeJumpMinDrop { get; init; } = 3.6f;

    public float EdgeJumpMaxDrop { get; init; } = 8f;

    public float GroundTolerance { get; init; } = 0.3f;

    public int CustomizationVersion { get; init; }

    public string ComputeBuildSignature()
    {
        var sb = new StringBuilder(256);
        AppendFloat(nameof(CellSize),         CellSize);
        AppendFloat(nameof(CellHeight),       CellHeight);
        AppendFloat(nameof(TileWorldSize),    TileWorldSize);
        AppendFloat(nameof(AgentRadius),      AgentRadius);
        AppendFloat(nameof(AgentHeight),      AgentHeight);
        AppendFloat(nameof(AgentMaxClimb),    AgentMaxClimb);
        AppendFloat(nameof(AgentMaxSlopeDeg), AgentMaxSlopeDeg);
        AppendInt(nameof(Filtering), (int)Filtering);
        AppendFloat(nameof(RegionMinSize),   RegionMinSize);
        AppendFloat(nameof(RegionMergeSize), RegionMergeSize);
        AppendInt(nameof(Partitioning), (int)Partitioning);
        AppendFloat(nameof(PolyMaxEdgeLen),             PolyMaxEdgeLen);
        AppendFloat(nameof(PolyMaxSimplificationError), PolyMaxSimplificationError);
        AppendInt(nameof(PolyMaxVerts), PolyMaxVerts);
        AppendFloat(nameof(DetailSampleDist),     DetailSampleDist);
        AppendFloat(nameof(DetailMaxSampleError), DetailMaxSampleError);
        AppendBool(nameof(FastBuild),               FastBuild);
        AppendBool(nameof(GenerateUpwardJumpLinks), GenerateUpwardJumpLinks);
        AppendBool(nameof(GenerateClimbDownLinks),  GenerateClimbDownLinks);
        AppendBool(nameof(GenerateEdgeJumpLinks),   GenerateEdgeJumpLinks);
        AppendFloat(nameof(MaxUpwardJumpHeight), MaxUpwardJumpHeight);
        AppendFloat(nameof(ClimbDownMinHeight),  ClimbDownMinHeight);
        AppendFloat(nameof(ClimbDownMaxHeight),  ClimbDownMaxHeight);
        AppendFloat(nameof(EdgeJumpMinDrop),     EdgeJumpMinDrop);
        AppendFloat(nameof(EdgeJumpMaxDrop),     EdgeJumpMaxDrop);
        AppendFloat(nameof(GroundTolerance),     GroundTolerance);
        return sb.ToString();

        void AppendFloat
        (
            string key,
            float  value
        ) =>
            sb.Append(key).Append('=').Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(';');

        void AppendInt
        (
            string key,
            int    value
        ) =>
            sb.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append(';');

        void AppendBool
        (
            string key,
            bool   value
        ) =>
            sb.Append(key).Append('=').Append
            (
                value ?
                    '1' :
                    '0'
            ).Append(';');
    }
}
