using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Navex.Core.Build.Ground;

namespace Navex.UI.Windows;

internal sealed partial class DebugWindow
{
    private static readonly JsonSerializerOptions BuildDiagnosticsJsonOptions = new()
    {
        WriteIndented = true
    };

    private void DrawBuildSection()
    {
        var diagnostics = dataLoader.LatestGroundBuildDiagnostics;
        var progress    = dataLoader.GroundLoadProgress;

        NavexTheme.DrawCard
        (
            "地面构建状态",
            () =>
            {
                if (progress >= 0f)
                    ImGui.ProgressBar(progress, new(-1f, 0f), $"地面加载与构建 {progress:P1}");
                else if (diagnostics?.CompletedTileCount == diagnostics?.PlannedTileCount && diagnostics != null)
                    ImGui.TextUnformatted("最近一次地面构建已完成。重新加载区域或缓存后会开始新的采样。");
                else
                    ImGui.TextUnformatted("当前没有地面构建任务。");

                var planned = dataLoader.GroundPlannedTileCount;
                var hits    = dataLoader.GroundCacheHitTileCount;
                var pending = dataLoader.GroundTilesToBuildCount;

                if (planned >= 0)
                    ImGui.TextUnformatted($"完整 tile 数：{planned} | 缓存命中：{hits} | 本次构建：{pending}");

                if (dataLoader.GroundCacheReadMs >= 0d)
                    ImGui.TextUnformatted($"缓存读取 {dataLoader.GroundCacheReadMs:f2} ms | 缓存提交与重读 {dataLoader.GroundCommitAndReadMs:f2} ms");

                if (dataLoader.GroundSceneCaptureMs >= 0d)
                {
                    ImGui.TextUnformatted
                    (
                        $"场景捕获 {dataLoader.GroundSceneCaptureMs:f2} ms | 场景提取 {dataLoader.GroundSceneExtractMs:f2} ms | 完整 tile 计划 {dataLoader.GroundSceneTilePlanMs:f2} ms | 潜水层 {dataLoader.GroundDiveLayerMs:f2} ms | 缓存差异查询 {dataLoader.GroundMissingTileLookupMs:f2} ms"
                    );
                }

                if (diagnostics == null)
                {
                    NavexTheme.DrawHelpText("等待 Worker 完成首个 tile 并回传统计。完整缓存命中时不会启动 Worker。");
                    return;
                }

                ImGui.TextUnformatted
                (
                    $"Worker 已运行 {diagnostics.ElapsedMs:f0} ms | tile {diagnostics.CompletedTileCount}/{diagnostics.PlannedTileCount} | tile-job {diagnostics.TileJobCount}"
                );

                if (diagnostics.WorkerElapsedMs > 0d)
                {
                    ImGui.TextUnformatted
                    (
                        $"Worker 全流程 {diagnostics.WorkerElapsedMs:f2} ms | tile 计划 {diagnostics.TilePlanMs:f2} ms | tile 构建墙钟 {diagnostics.TileBuildWallMs:f2} ms | 增量包写入 {diagnostics.DeltaWriteMs:f2} ms"
                    );
                }

                ImGui.TextUnformatted
                (
                    $"输入几何：mesh {diagnostics.SceneMeshCount} | instance {diagnostics.SceneInstanceCount} | part {diagnostics.ScenePartCount} | 顶点 {diagnostics.SceneVertexCount:N0} | 三角形 {diagnostics.ScenePrimitiveCount:N0}"
                );

                if (ImGui.SmallButton("复制诊断 JSON"))
                    ImGui.SetClipboardText(JsonSerializer.Serialize(diagnostics, BuildDiagnosticsJsonOptions));
            }
        );

        if (diagnostics == null)
            return;

        NavexTheme.DrawCard
        (
            "几何处理与产量",
            () =>
            {
                ImGui.TextUnformatted
                (
                    $"顶点变换 {diagnostics.TransformedVertexCount:N0} | 三角形检查 {diagnostics.InspectedTriangleCount:N0} | 忽略/体积面 {diagnostics.RejectedPrimitiveCount:N0} | tile 外 {diagnostics.OutsideTileTriangleCount:N0} | 零面积 {diagnostics.DegenerateTriangleCount:N0} | 提交栅格 {diagnostics.SubmittedTriangleCount:N0}"
                );
                ImGui.TextUnformatted
                (
                    $"Compact span {diagnostics.CompactSpanCount:N0} | 侵蚀后非空 span {diagnostics.NonNullSpanCount:N0} | polygon {diagnostics.PolygonCount:N0} | 下落链接 {diagnostics.DropDownLinkCount:N0} | 上跳链接 {diagnostics.UpwardJumpLinkCount:N0}"
                );

                if (diagnostics.SceneVertexCount > 0)
                {
                    var transformRatio = diagnostics.TransformedVertexCount / (double)diagnostics.SceneVertexCount;
                    ImGui.TextUnformatted($"顶点重复变换倍率：{transformRatio:f2}x（tile 重叠与重复 job 会提高该值）");
                }
            }
        );

        NavexTheme.DrawCard
        (
            "阶段耗时（并行累计）",
            () => DrawBuildStageTable(diagnostics)
        );

        NavexTheme.DrawCard
        (
            "跳跃链接构建明细（并行累计）",
            () => DrawJumpLinkBuildDiagnostics(diagnostics.JumpLinks)
        );

        NavexTheme.DrawCard
        (
            "慢 Tile 跳跃链接明细",
            () => DrawSlowJumpLinkBuildDiagnostics(diagnostics.SlowTiles)
        );

        NavexTheme.DrawCard
        (
            "最慢 tile（最多 32 个）",
            () => DrawSlowBuildTiles(diagnostics.SlowTiles)
        );
    }

    private static void DrawBuildStageTable
    (
        GroundBuildDiagnostics diagnostics
    )
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var table = Dalamud.Interface.Utility.Raii.ImRaii.Table
        (
            "##GroundBuildStages",
            3,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable,
            new(0f, 0f)
        );

        if (!table)
            return;

        ImGui.TableSetupColumn("阶段",             ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("累计 ms",          ImGuiTableColumnFlags.WidthFixed, 92f  * scale);
        ImGui.TableSetupColumn("每完成 tile 平均 ms", ImGuiTableColumnFlags.WidthFixed, 140f * scale);
        ImGui.TableHeadersRow();

        var completed = Math.Max(1, diagnostics.CompletedTileCount);
        var stages = new (string Name, double ElapsedMs)[]
        {
            ("tile 计划生成", diagnostics.TilePlanMs), ("三角形变换与栅格化", diagnostics.RasterMs), ("低空间过滤", diagnostics.LowHeightFilterMs),
            ("Compact heightfield", diagnostics.CompactHeightfieldMs), ("球体侵蚀", diagnostics.SphereErosionMs), ("区域生成", diagnostics.RegionMs),
            ("轮廓与 polygon mesh", diagnostics.ContourAndPolyMeshMs), ("Detail mesh", diagnostics.DetailMeshMs), ("跳跃链接", diagnostics.JumpLinkMs),
            ("Detour tile 数据", diagnostics.NavMeshDataMs), ("增量包写入", diagnostics.DeltaWriteMs)
        };

        foreach (var stage in stages)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted(stage.Name);
            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted($"{stage.ElapsedMs:f2}");
            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted($"{stage.ElapsedMs / completed:f2}");
        }
    }

    private static void DrawSlowBuildTiles
    (
        IReadOnlyList<GroundTileBuildDiagnostics> tiles
    )
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var table = Dalamud.Interface.Utility.Raii.ImRaii.Table
        (
            "##GroundBuildSlowTiles",
            8,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
            new(0f, 260f * scale)
        );

        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Tile",      ImGuiTableColumnFlags.WidthFixed, 68f  * scale);
        ImGui.TableSetupColumn("总 ms",      ImGuiTableColumnFlags.WidthFixed, 72f  * scale);
        ImGui.TableSetupColumn("Job",       ImGuiTableColumnFlags.WidthFixed, 48f  * scale);
        ImGui.TableSetupColumn("三角形检查/提交",  ImGuiTableColumnFlags.WidthFixed, 128f * scale);
        ImGui.TableSetupColumn("Span → 非空", ImGuiTableColumnFlags.WidthFixed, 118f * scale);
        ImGui.TableSetupColumn("Polygon",   ImGuiTableColumnFlags.WidthFixed, 68f  * scale);
        ImGui.TableSetupColumn("侵蚀 ms",     ImGuiTableColumnFlags.WidthFixed, 72f  * scale);
        ImGui.TableSetupColumn("栅格 ms",     ImGuiTableColumnFlags.WidthFixed, 72f  * scale);
        ImGui.TableHeadersRow();

        foreach (var tile in tiles)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted($"{tile.TileX}, {tile.TileZ}");
            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted($"{tile.TotalMs:f2}");
            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted(tile.JobCount.ToString());
            ImGui.TableSetColumnIndex(3);
            ImGui.TextUnformatted($"{tile.InspectedTriangleCount:N0}/{tile.SubmittedTriangleCount:N0}");
            ImGui.TableSetColumnIndex(4);
            ImGui.TextUnformatted($"{tile.CompactSpanCount:N0} → {tile.NonNullSpanCount:N0}");
            ImGui.TableSetColumnIndex(5);
            ImGui.TextUnformatted(tile.PolygonCount.ToString("N0"));
            ImGui.TableSetColumnIndex(6);
            ImGui.TextUnformatted($"{tile.SphereErosionMs:f2}");
            ImGui.TableSetColumnIndex(7);
            ImGui.TextUnformatted($"{tile.RasterMs:f2}");
        }
    }

    private static void DrawJumpLinkBuildDiagnostics
    (
        GroundJumpLinkDiagnostics diagnostics
    )
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var table = Dalamud.Interface.Utility.Raii.ImRaii.Table
        (
            "##GroundJumpLinkBuildDiagnostics",
            3,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable,
            new(0f, 0f)
        );

        if (!table)
            return;

        ImGui.TableSetupColumn("指标",    ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("下落链接",  ImGuiTableColumnFlags.WidthFixed, 112f * scale);
        ImGui.TableSetupColumn("向上跳链接", ImGuiTableColumnFlags.WidthFixed, 112f * scale);
        ImGui.TableHeadersRow();

        var rows = new (string Name, string DropDown, string Upward)[]
        {
            ("扫描边数", diagnostics.DropDown.EdgeCount.ToString("N0"), diagnostics.Upward.EdgeCount.ToString("N0")),
            ("边提取 ms", diagnostics.DropDown.EdgeExtractionMs.ToString("f2"), diagnostics.Upward.EdgeExtractionMs.ToString("f2")),
            ("地面查询初始化", diagnostics.DropDown.GroundQueryBuildCount.ToString("N0"), diagnostics.Upward.GroundQueryBuildCount.ToString("N0")),
            ("地面查询耗时 ms", diagnostics.DropDown.GroundQueryMs.ToString("f2"), diagnostics.Upward.GroundQueryMs.ToString("f2")),
            ("短边跳过", diagnostics.DropDown.ShortEdgeCount.ToString("N0"), diagnostics.Upward.ShortEdgeCount.ToString("N0")),
            ("孤立边跳过", diagnostics.DropDown.IsolatedEdgeCount.ToString("N0"), diagnostics.Upward.IsolatedEdgeCount.ToString("N0")),
            ("地面采样点", diagnostics.DropDown.GroundSampleCount.ToString("N0"), diagnostics.Upward.GroundSampleCount.ToString("N0")),
            ("地面采样 ms", diagnostics.DropDown.GroundSampleMs.ToString("f2"), diagnostics.Upward.GroundSampleMs.ToString("f2")),
            ("轨迹起终点组合", diagnostics.DropDown.TrajectoryPairCount.ToString("N0"), diagnostics.Upward.TrajectoryPairCount.ToString("N0")),
            ("有效轨迹", diagnostics.DropDown.ValidTrajectoryCount.ToString("N0"), diagnostics.Upward.ValidTrajectoryCount.ToString("N0")),
            ("球体碰撞检查", diagnostics.DropDown.TrajectoryCollisionCheckCount.ToString("N0"), diagnostics.Upward.TrajectoryCollisionCheckCount.ToString("N0")),
            ("碰撞淘汰轨迹", diagnostics.DropDown.CollisionRejectedTrajectoryCount.ToString("N0"), diagnostics.Upward.CollisionRejectedTrajectoryCount.ToString("N0")),
            ("轨迹采样 ms", diagnostics.DropDown.TrajectorySampleMs.ToString("f2"), diagnostics.Upward.TrajectorySampleMs.ToString("f2")),
            ("分段网格单元", diagnostics.DropDown.SegmentGridCellCount.ToString("N0"), diagnostics.Upward.SegmentGridCellCount.ToString("N0")),
            ("可达连通区域", diagnostics.DropDown.ReachableRegionCount.ToString("N0"), diagnostics.Upward.ReachableRegionCount.ToString("N0")),
            ("连通分段 ms", diagnostics.DropDown.SegmentBuildMs.ToString("f2"), diagnostics.Upward.SegmentBuildMs.ToString("f2")),
            ("候选采样点", diagnostics.DropDown.CandidateSampleCount.ToString("N0"), diagnostics.Upward.CandidateSampleCount.ToString("N0")),
            ("多边形定位查询", diagnostics.DropDown.PolyResolutionCount.ToString("N0"), diagnostics.Upward.PolyResolutionCount.ToString("N0")),
            ("多边形定位失败", diagnostics.DropDown.PolyResolutionFailureCount.ToString("N0"), diagnostics.Upward.PolyResolutionFailureCount.ToString("N0")),
            ("寻路查询", diagnostics.DropDown.PathQueryCount.ToString("N0"), diagnostics.Upward.PathQueryCount.ToString("N0")),
            ("寻路判为可步行", diagnostics.DropDown.PathQueryWalkableCount.ToString("N0"), diagnostics.Upward.PathQueryWalkableCount.ToString("N0")),
            ("重复候选淘汰", diagnostics.DropDown.RedundantCandidateCount.ToString("N0"), diagnostics.Upward.RedundantCandidateCount.ToString("N0")),
            ("候选筛选 ms", diagnostics.DropDown.CandidateFilterMs.ToString("f2"), diagnostics.Upward.CandidateFilterMs.ToString("f2")),
            ("生成链接对象", diagnostics.DropDown.GeneratedLinkCount.ToString("N0"), diagnostics.Upward.GeneratedLinkCount.ToString("N0")),
            ("写入 OffMesh ms", diagnostics.DropDown.AddOffMeshMs.ToString("f2"), diagnostics.Upward.AddOffMeshMs.ToString("f2"))
        };

        foreach (var row in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted(row.Name);
            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted(row.DropDown);
            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted(row.Upward);
        }
    }

    private static void DrawSlowJumpLinkBuildDiagnostics
    (
        IReadOnlyList<GroundTileBuildDiagnostics> tiles
    )
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var table = Dalamud.Interface.Utility.Raii.ImRaii.Table
        (
            "##GroundSlowJumpLinkBuildDiagnostics",
            10,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
            new(0f, 240f * scale)
        );

        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Tile",    ImGuiTableColumnFlags.WidthFixed, 68f * scale);
        ImGui.TableSetupColumn("链接 ms",   ImGuiTableColumnFlags.WidthFixed, 76f * scale);
        ImGui.TableSetupColumn("下落轨迹 ms", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("上跳轨迹 ms", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("下落筛选 ms", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("上跳筛选 ms", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("下落组合",    ImGuiTableColumnFlags.WidthFixed, 82f * scale);
        ImGui.TableSetupColumn("上跳组合",    ImGuiTableColumnFlags.WidthFixed, 82f * scale);
        ImGui.TableSetupColumn("下落碰撞",    ImGuiTableColumnFlags.WidthFixed, 82f * scale);
        ImGui.TableSetupColumn("上跳碰撞",    ImGuiTableColumnFlags.WidthFixed, 82f * scale);
        ImGui.TableHeadersRow();

        foreach (var tile in tiles)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted($"{tile.TileX}, {tile.TileZ}");
            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted($"{tile.JumpLinkMs:f2}");
            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted($"{tile.JumpLinks.DropDown.TrajectorySampleMs:f2}");
            ImGui.TableSetColumnIndex(3);
            ImGui.TextUnformatted($"{tile.JumpLinks.Upward.TrajectorySampleMs:f2}");
            ImGui.TableSetColumnIndex(4);
            ImGui.TextUnformatted($"{tile.JumpLinks.DropDown.CandidateFilterMs:f2}");
            ImGui.TableSetColumnIndex(5);
            ImGui.TextUnformatted($"{tile.JumpLinks.Upward.CandidateFilterMs:f2}");
            ImGui.TableSetColumnIndex(6);
            ImGui.TextUnformatted(tile.JumpLinks.DropDown.TrajectoryPairCount.ToString("N0"));
            ImGui.TableSetColumnIndex(7);
            ImGui.TextUnformatted(tile.JumpLinks.Upward.TrajectoryPairCount.ToString("N0"));
            ImGui.TableSetColumnIndex(8);
            ImGui.TextUnformatted(tile.JumpLinks.DropDown.TrajectoryCollisionCheckCount.ToString("N0"));
            ImGui.TableSetColumnIndex(9);
            ImGui.TextUnformatted(tile.JumpLinks.Upward.TrajectoryCollisionCheckCount.ToString("N0"));
        }
    }
}
