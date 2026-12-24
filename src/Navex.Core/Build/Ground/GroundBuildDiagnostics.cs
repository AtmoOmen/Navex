namespace Navex.Core.Build.Ground;

public sealed record GroundBuildDiagnostics
(
    DateTimeOffset                            StartedAtUtc,
    double                                    ElapsedMs,
    int                                       SceneMeshCount,
    int                                       SceneInstanceCount,
    int                                       ScenePartCount,
    long                                      SceneVertexCount,
    long                                      ScenePrimitiveCount,
    int                                       PlannedTileCount,
    int                                       CompletedTileCount,
    long                                      TileJobCount,
    long                                      TransformedVertexCount,
    long                                      InspectedTriangleCount,
    long                                      RejectedPrimitiveCount,
    long                                      OutsideTileTriangleCount,
    long                                      DegenerateTriangleCount,
    long                                      SubmittedTriangleCount,
    long                                      CompactSpanCount,
    long                                      NonNullSpanCount,
    long                                      PolygonCount,
    long                                      DropDownLinkCount,
    long                                      UpwardJumpLinkCount,
    double                                    RasterMs,
    double                                    LowHeightFilterMs,
    double                                    CompactHeightfieldMs,
    double                                    SphereErosionMs,
    double                                    RegionMs,
    double                                    ContourAndPolyMeshMs,
    double                                    DetailMeshMs,
    double                                    JumpLinkMs,
    double                                    NavMeshDataMs,
    IReadOnlyList<GroundTileBuildDiagnostics> SlowTiles
)
{
    public GroundJumpLinkDiagnostics JumpLinks { get; init; } = GroundJumpLinkDiagnostics.Empty;

    public double TilePlanMs { get; init; }

    public double TileBuildWallMs { get; init; }

    public double DeltaWriteMs { get; init; }

    public double WorkerElapsedMs { get; init; }
}

public sealed record GroundTileBuildDiagnostics
(
    int    TileX,
    int    TileZ,
    int    JobCount,
    long   TransformedVertexCount,
    long   InspectedTriangleCount,
    long   RejectedPrimitiveCount,
    long   OutsideTileTriangleCount,
    long   DegenerateTriangleCount,
    long   SubmittedTriangleCount,
    int    CompactSpanCount,
    int    NonNullSpanCount,
    int    PolygonCount,
    int    DropDownLinkCount,
    int    UpwardJumpLinkCount,
    double RasterMs,
    double LowHeightFilterMs,
    double CompactHeightfieldMs,
    double SphereErosionMs,
    double RegionMs,
    double ContourAndPolyMeshMs,
    double DetailMeshMs,
    double JumpLinkMs,
    double NavMeshDataMs
)
{
    public GroundJumpLinkDiagnostics JumpLinks { get; init; } = GroundJumpLinkDiagnostics.Empty;

    public double TotalMs =>
        RasterMs             +
        LowHeightFilterMs    +
        CompactHeightfieldMs +
        SphereErosionMs      +
        RegionMs             +
        ContourAndPolyMeshMs +
        DetailMeshMs         +
        JumpLinkMs           +
        NavMeshDataMs;
}
