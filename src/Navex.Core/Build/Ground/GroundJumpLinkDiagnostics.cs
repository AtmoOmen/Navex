using DotRecast.Detour.Extras.Jumplink;

namespace Navex.Core.Build.Ground;

public sealed record GroundJumpLinkDiagnostics
(
    GroundJumpLinkTypeDiagnostics DropDown,
    GroundJumpLinkTypeDiagnostics Upward
)
{
    public static GroundJumpLinkDiagnostics Empty { get; } = new(new(), new());

    public GroundJumpLinkDiagnostics Add
    (
        GroundJumpLinkDiagnostics other
    ) => new(DropDown.Add(other.DropDown), Upward.Add(other.Upward));
}

public sealed record GroundJumpLinkTypeDiagnostics
{
    public double EdgeExtractionMs { get; init; }

    public double GroundQueryMs { get; init; }

    public int GroundQueryBuildCount { get; init; }

    public int EdgeCount { get; init; }

    public int ShortEdgeCount { get; init; }

    public int IsolatedEdgeCount { get; init; }

    public long GroundSampleCount { get; init; }

    public double GroundSampleMs { get; init; }

    public long TrajectoryPairCount { get; init; }

    public long ValidTrajectoryCount { get; init; }

    public long TrajectoryCollisionCheckCount { get; init; }

    public long CollisionRejectedTrajectoryCount { get; init; }

    public double TrajectorySampleMs { get; init; }

    public long SegmentGridCellCount { get; init; }

    public long ReachableRegionCount { get; init; }

    public double SegmentBuildMs { get; init; }

    public long CandidateSampleCount { get; init; }

    public long PolyResolutionCount { get; init; }

    public long PolyResolutionFailureCount { get; init; }

    public long PathQueryCount { get; init; }

    public long PathQueryWalkableCount { get; init; }

    public long RedundantCandidateCount { get; init; }

    public double CandidateFilterMs { get; init; }

    public int GeneratedLinkCount { get; init; }

    public double AddOffMeshMs { get; init; }

    public static GroundJumpLinkTypeDiagnostics From
    (
        DtJumpLinkBuildDiagnostics diagnostics,
        double                     addOffMeshMs
    ) => new()
    {
        EdgeExtractionMs                 = diagnostics.EdgeExtractionMs,
        GroundQueryMs                    = diagnostics.GroundQueryMs,
        GroundQueryBuildCount            = diagnostics.GroundQueryBuildCount,
        EdgeCount                        = diagnostics.EdgeCount,
        ShortEdgeCount                   = diagnostics.ShortEdgeCount,
        IsolatedEdgeCount                = diagnostics.IsolatedEdgeCount,
        GroundSampleCount                = diagnostics.GroundSampleCount,
        GroundSampleMs                   = diagnostics.GroundSampleMs,
        TrajectoryPairCount              = diagnostics.TrajectoryPairCount,
        ValidTrajectoryCount             = diagnostics.ValidTrajectoryCount,
        TrajectoryCollisionCheckCount    = diagnostics.TrajectoryCollisionCheckCount,
        CollisionRejectedTrajectoryCount = diagnostics.CollisionRejectedTrajectoryCount,
        TrajectorySampleMs               = diagnostics.TrajectorySampleMs,
        SegmentGridCellCount             = diagnostics.SegmentGridCellCount,
        ReachableRegionCount             = diagnostics.ReachableRegionCount,
        SegmentBuildMs                   = diagnostics.SegmentBuildMs,
        CandidateSampleCount             = diagnostics.CandidateSampleCount,
        PolyResolutionCount              = diagnostics.PolyResolutionCount,
        PolyResolutionFailureCount       = diagnostics.PolyResolutionFailureCount,
        PathQueryCount                   = diagnostics.PathQueryCount,
        PathQueryWalkableCount           = diagnostics.PathQueryWalkableCount,
        RedundantCandidateCount          = diagnostics.RedundantCandidateCount,
        CandidateFilterMs                = diagnostics.CandidateFilterMs,
        GeneratedLinkCount               = diagnostics.GeneratedLinkCount,
        AddOffMeshMs                     = addOffMeshMs
    };

    public GroundJumpLinkTypeDiagnostics Add
    (
        GroundJumpLinkTypeDiagnostics other
    ) => new()
    {
        EdgeExtractionMs                 = EdgeExtractionMs                 + other.EdgeExtractionMs,
        GroundQueryMs                    = GroundQueryMs                    + other.GroundQueryMs,
        GroundQueryBuildCount            = GroundQueryBuildCount            + other.GroundQueryBuildCount,
        EdgeCount                        = EdgeCount                        + other.EdgeCount,
        ShortEdgeCount                   = ShortEdgeCount                   + other.ShortEdgeCount,
        IsolatedEdgeCount                = IsolatedEdgeCount                + other.IsolatedEdgeCount,
        GroundSampleCount                = GroundSampleCount                + other.GroundSampleCount,
        GroundSampleMs                   = GroundSampleMs                   + other.GroundSampleMs,
        TrajectoryPairCount              = TrajectoryPairCount              + other.TrajectoryPairCount,
        ValidTrajectoryCount             = ValidTrajectoryCount             + other.ValidTrajectoryCount,
        TrajectoryCollisionCheckCount    = TrajectoryCollisionCheckCount    + other.TrajectoryCollisionCheckCount,
        CollisionRejectedTrajectoryCount = CollisionRejectedTrajectoryCount + other.CollisionRejectedTrajectoryCount,
        TrajectorySampleMs               = TrajectorySampleMs               + other.TrajectorySampleMs,
        SegmentGridCellCount             = SegmentGridCellCount             + other.SegmentGridCellCount,
        ReachableRegionCount             = ReachableRegionCount             + other.ReachableRegionCount,
        SegmentBuildMs                   = SegmentBuildMs                   + other.SegmentBuildMs,
        CandidateSampleCount             = CandidateSampleCount             + other.CandidateSampleCount,
        PolyResolutionCount              = PolyResolutionCount              + other.PolyResolutionCount,
        PolyResolutionFailureCount       = PolyResolutionFailureCount       + other.PolyResolutionFailureCount,
        PathQueryCount                   = PathQueryCount                   + other.PathQueryCount,
        PathQueryWalkableCount           = PathQueryWalkableCount           + other.PathQueryWalkableCount,
        RedundantCandidateCount          = RedundantCandidateCount          + other.RedundantCandidateCount,
        CandidateFilterMs                = CandidateFilterMs                + other.CandidateFilterMs,
        GeneratedLinkCount               = GeneratedLinkCount               + other.GeneratedLinkCount,
        AddOffMeshMs                     = AddOffMeshMs                     + other.AddOffMeshMs
    };
}
