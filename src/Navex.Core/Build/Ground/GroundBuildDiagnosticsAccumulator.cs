using System.Diagnostics;

namespace Navex.Core.Build.Ground;

internal sealed class GroundBuildDiagnosticsAccumulator
(
    BuildScene scene,
    int        plannedTileCount,
    long       startedAt
)
{
    private readonly Lock sync = new();

    private readonly DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;

    private readonly int sceneInstanceCount = scene.Meshes.Values.Sum(mesh => mesh.Instances.Count);

    private readonly int scenePartCount = scene.Meshes.Values.Sum(mesh => mesh.Parts.Count);

    private readonly long sceneVertexCount = scene.Meshes.Values.SelectMany(mesh => mesh.Parts).Sum(part => (long)part.Vertices.Count);

    private readonly long scenePrimitiveCount = scene.Meshes.Values.SelectMany(mesh => mesh.Parts).Sum(part => (long)part.Primitives.Count);

    private readonly List<GroundTileBuildDiagnostics> slowTiles = [];

    private int completedTileCount;

    private long tileJobCount;

    private long transformedVertexCount;

    private long inspectedTriangleCount;

    private long rejectedPrimitiveCount;

    private long outsideTileTriangleCount;

    private long degenerateTriangleCount;

    private long submittedTriangleCount;

    private long compactSpanCount;

    private long nonNullSpanCount;

    private long polygonCount;

    private long dropDownLinkCount;

    private long upwardJumpLinkCount;

    private double rasterMs;

    private double lowHeightFilterMs;

    private double compactHeightfieldMs;

    private double sphereErosionMs;

    private double regionMs;

    private double contourAndPolyMeshMs;

    private double detailMeshMs;

    private double jumpLinkMs;

    private GroundJumpLinkDiagnostics jumpLinks = GroundJumpLinkDiagnostics.Empty;

    private double navMeshDataMs;

    public void Add
    (
        GroundTileBuildDiagnostics tile
    )
    {
        lock (sync)
        {
            completedTileCount++;
            tileJobCount             += tile.JobCount;
            transformedVertexCount   += tile.TransformedVertexCount;
            inspectedTriangleCount   += tile.InspectedTriangleCount;
            rejectedPrimitiveCount   += tile.RejectedPrimitiveCount;
            outsideTileTriangleCount += tile.OutsideTileTriangleCount;
            degenerateTriangleCount  += tile.DegenerateTriangleCount;
            submittedTriangleCount   += tile.SubmittedTriangleCount;
            compactSpanCount         += tile.CompactSpanCount;
            nonNullSpanCount         += tile.NonNullSpanCount;
            polygonCount             += tile.PolygonCount;
            dropDownLinkCount        += tile.DropDownLinkCount;
            upwardJumpLinkCount      += tile.UpwardJumpLinkCount;
            rasterMs                 += tile.RasterMs;
            lowHeightFilterMs        += tile.LowHeightFilterMs;
            compactHeightfieldMs     += tile.CompactHeightfieldMs;
            sphereErosionMs          += tile.SphereErosionMs;
            regionMs                 += tile.RegionMs;
            contourAndPolyMeshMs     += tile.ContourAndPolyMeshMs;
            detailMeshMs             += tile.DetailMeshMs;
            jumpLinkMs               += tile.JumpLinkMs;
            jumpLinks                =  jumpLinks.Add(tile.JumpLinks);
            navMeshDataMs            += tile.NavMeshDataMs;

            slowTiles.Add(tile);
            slowTiles.Sort((left, right) => right.TotalMs.CompareTo(left.TotalMs));

            if (slowTiles.Count > MAX_SLOW_TILES)
                slowTiles.RemoveAt(slowTiles.Count - 1);

        }
    }

    public int CompletedTileCount
    {
        get
        {
            lock (sync)
            {
                return completedTileCount;
            }
        }
    }

    public GroundBuildDiagnostics Snapshot
    {
        get
        {
            lock (sync)
            {
                return CreateSnapshot();
            }
        }
    }

    private GroundBuildDiagnostics CreateSnapshot() =>
        new
        (
            startedAtUtc,
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
            scene.Meshes.Count,
            sceneInstanceCount,
            scenePartCount,
            sceneVertexCount,
            scenePrimitiveCount,
            plannedTileCount,
            completedTileCount,
            tileJobCount,
            transformedVertexCount,
            inspectedTriangleCount,
            rejectedPrimitiveCount,
            outsideTileTriangleCount,
            degenerateTriangleCount,
            submittedTriangleCount,
            compactSpanCount,
            nonNullSpanCount,
            polygonCount,
            dropDownLinkCount,
            upwardJumpLinkCount,
            rasterMs,
            lowHeightFilterMs,
            compactHeightfieldMs,
            sphereErosionMs,
            regionMs,
            contourAndPolyMeshMs,
            detailMeshMs,
            jumpLinkMs,
            navMeshDataMs,
            [.. slowTiles]
        )
        {
            JumpLinks = jumpLinks
        };

    #region 常量

    private const int MAX_SLOW_TILES = 32;

    #endregion
}
