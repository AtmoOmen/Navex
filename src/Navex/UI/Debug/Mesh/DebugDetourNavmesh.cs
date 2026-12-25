using System.Numerics;
using Dalamud.Bindings.ImGui;
using DotRecast.Detour;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Extensions;
using System.Diagnostics;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Common.Components;
using Navex.UI.Debug.Recast;
using Navex.UI.Rendering;

namespace Navex.UI.Debug.Mesh;

using static DtDetour;

public class DebugDetourNavmesh
(
    DtNavMesh       navmesh,
    DtNavMeshQuery? query,
    List<long>      queryPath,
    UITree          tree,
    DebugDrawer     dd
)
    : DebugRecast
{
    private struct PerTile
    {
        public EffectMesh.Data? VisuRough;
        public EffectMesh.Data? VisuDetail;
        public EffectMesh.Data? VisuDetailBatched;
        public EffectLine.Data? VisuDetailLines;
    }

    private readonly PerTile[] perTile                            = new PerTile[navmesh.GetParams().maxTiles];
    private readonly List<int> visibleTileIndices                 = [];
    private          float     closedListRenderHorizontalDistance = 50f;
    private          float     closedListRenderVerticalDistance   = 10f;

    private static readonly Vector4 ColAreaNull        = new(0.00f, 0.00f, 0.00f, 0.25f);
    private static readonly Vector4 ColAreaGround      = new(0.00f, 0.75f, 1.00f, 0.50f);
    private static readonly Vector4 ColAreaClimb       = new(0.18f, 0.80f, 0.44f, 0.60f);
    private static readonly Vector4 ColAreaJump        = new(0.20f, 0.60f, 0.86f, 0.60f);
    private static readonly Vector4 ColAreaManual      = new(0.95f, 0.61f, 0.07f, 0.60f);
    private static readonly Vector4 ColAreaShortcut    = new(0.10f, 0.74f, 0.61f, 0.60f);
    private static readonly Vector4 ColAreaTeleport    = new(0.91f, 0.30f, 0.24f, 0.60f);
    private static readonly Vector4 ColAreaClientPath  = new(0.65f, 0.36f, 0.95f, 0.60f);
    private static readonly Vector4 ColAreaUnreachable = new(0.50f, 0.50f, 0.50f, 0.65f);
    private static readonly Vector4 ColClosedList      = new(1.00f, 0.75f, 1.00f, 0.50f);
    private static readonly Vector4 ColLineBoundary    = new(0.04f, 0.04f, 0.04f, 0.90f);
    private static readonly Vector4 ColLineInternal    = new(0.04f, 0.04f, 0.04f, 0.40f);

    private enum InstanceID
    {
        Tile,
        AreaNull,
        AreaGround,
        AreaClimb,
        AreaJump,
        AreaManual,
        AreaShortcut,
        AreaTeleport,
        AreaClientPath,
        AreaUnreachable,
        ClosedList,
        Count
    }

    public override void Dispose()
    {
        foreach (var tile in perTile)
        {
            tile.VisuRough?.Dispose();
            tile.VisuDetail?.Dispose();
            tile.VisuDetailBatched?.Dispose();
            tile.VisuDetailLines?.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    public void DrawPersistentOverlay
    (
        float horizontalDistance,
        float verticalDistance
    )
    {
        closedListRenderHorizontalDistance = horizontalDistance;
        closedListRenderVerticalDistance   = verticalDistance;
        VisualizeWithClosedList();
    }

    public void Draw()
    {
        DrawMesh();
        DrawQuery();
    }

    private void DrawMesh()
    {
        using var nr = tree.Node("Detour 导航网格");
        if (!nr.Opened)
            return;

        ref readonly var param = ref navmesh.GetParams();
        tree.LeafNode($"原点：{param.orig}");
        tree.LeafNode($"区块大小：{param.tileWidth:f3}x{param.tileHeight:f3} (每区块最多 {param.maxPolys} 个多边形)");
        ImGui.SetNextItemWidth(220 * ImGui.GetIO().FontGlobalScale);
        ImGui.SliderFloat("ClosedList 水平渲染距离###closedListRenderHorizontalDistance", ref closedListRenderHorizontalDistance, 2f, 500f, "%.0f");
        ImGui.SetNextItemWidth(220 * ImGui.GetIO().FontGlobalScale);
        ImGui.SliderFloat("ClosedList 垂直渲染距离###closedListRenderVerticalDistance", ref closedListRenderVerticalDistance, 1f, 100f, "%.0f");

        using var nt = tree.Node($"区块 (最多 {param.maxTiles} 个)###tiles");
        if (nt.SelectedOrHovered)
            VisualizeWithClosedList();

        if (nt.Opened)
        {
            for (var i = 0; i < param.maxTiles; ++i)
            {
                var tile = navmesh.GetTile(i);
                if (tile.data == null)
                    continue;
                using var ntile = tree.Node
                (
                    $"区块 {i} (位于 {tile.data.header.x}x{tile.data.header.y}x{tile.data.header.layer})：标志={tile.flags:X}，Salt={tile.salt}，基础多边形引用={navmesh.GetPolyRefBase(tile):X}###{i}"
                );
                if (!ntile.Opened)
                    continue;

                tree.LeafNode($"头部：Magic={tile.data.header.magic:X}，版本={tile.data.header.version}，用户 ID={tile.data.header.userId}");
                tree.LeafNode($"边界：[{tile.data.header.bmin}]-[{tile.data.header.bmax}] (量化因子={tile.data.header.bvQuantFactor})");

                using (var np = tree.Node($"多边形 ({tile.data.header.polyCount})"))
                {
                    if (np.SelectedOrHovered)
                        VisualizeRoughPolygons(tile, true);

                    if (np.Opened)
                    {
                        for (var j = 0; j < tile.data.header.polyCount; ++j)
                        {
                            var p       = tile.data.polys[j];
                            var polyRef = EncodePolyId(tile.salt, tile.index, p.index);
                            var flagText = TryGetPolyFlags(polyRef, out var polyFlags) ?
                                               $"{polyFlags:X}" :
                                               "<err>";
                            using var ntri = tree.Node
                                ($"{p.index} (0x{p.index:X})：{p.vertCount} 个顶点，标志={p.flags:X} / 实际标志={flagText}，面积类型={p.GetArea()}，多边形类型={p.GetPolyType()}");
                            if (ntri.SelectedOrHovered)
                                VisualizeRoughPolygon(tile, p, true);

                            if (ntri.Opened)
                            {
                                for (var k = 0; k < p.vertCount; ++k)
                                    if (tree.LeafNode($"{p.verts[k]} ({GetVertex(tile, p.verts[k])})，邻接={p.neis[k]:X}").SelectedOrHovered)
                                        VisualizeVertex(GetVertex(tile, p.verts[k]));

                                for (var k = p.firstLink; k != DT_NULL_LINK; k = tile.links[k].next)
                                {
                                    var link = tile.links[k];
                                    if (tree.LeafNode($"链接 {k}：引用={link.refs:X}，边缘={link.edge}，侧面={link.side}，bmin={link.bmin}，bmax={link.bmax}").SelectedOrHovered)
                                        VisualizeRoughPolygon(link.refs, true);
                                }
                            }
                        }
                    }
                }

                using (var nv = tree.Node($"顶点 ({tile.data.header.vertCount})"))
                {
                    if (nv.Opened)
                    {
                        for (var j = 0; j < tile.data.header.vertCount; ++j)
                            if (tree.LeafNode($"{j}: {GetVertex(tile, j):f3}").SelectedOrHovered)
                                VisualizeVertex(GetVertex(tile, j));
                    }
                }

                using (var nd = tree.Node
                           ($"细节网格 ({tile.data.header.detailMeshCount} 个子网格，共 {tile.data.header.detailVertCount} 个顶点，共 {tile.data.header.detailTriCount} 个图元)"))
                {
                    if (nd.SelectedOrHovered)
                        VisualizeDetailPolygons(tile, true);

                    if (nd.Opened)
                    {
                        for (var j = 0; j < tile.data.header.detailMeshCount; ++j)
                        {
                            var       poly = tile.data.polys[j];
                            ref var   sub  = ref tile.data.detailMeshes[j];
                            using var nsub = tree.Node($"{j}：基础顶点={poly.vertCount}");
                            if (nsub.SelectedOrHovered)
                                VisualizeDetailSubmesh(tile, j, true);
                            if (!nsub.Opened)
                                continue;

                            using (var np = tree.Node($"三角形 ({sub.triCount} 个三角形，起始于 {sub.triBase})"))
                            {
                                if (np.Opened)
                                {
                                    for (var k = 0; k < sub.triCount; ++k)
                                    {
                                        var offset  = (sub.triBase + k) * 4;
                                        var v1Index = tile.data.detailTris[offset];
                                        var v2Index = tile.data.detailTris[offset + 1];
                                        var v3Index = tile.data.detailTris[offset + 2];
                                        var flags   = tile.data.detailTris[offset + 3];
                                        var v1      = GetDetailVertex(tile, poly, v1Index);
                                        var v2      = GetDetailVertex(tile, poly, v2Index);
                                        var v3      = GetDetailVertex(tile, poly, v3Index);
                                        if (tree.LeafNode($"{k}: {v1Index}x{v2Index}x{v3Index} ({v1:f3}x{v2:f3}x{v3:f3})，标志={flags:X}").SelectedOrHovered)
                                            VisualizeTriangle(v1, v2, v3, 0xff000000, 2);
                                    }
                                }
                            }

                            using (var nv = tree.Node($"顶点 ({sub.vertCount} 个顶点，起始于 {sub.vertBase})"))
                            {
                                if (nv.Opened)
                                {
                                    for (var k = 0; k < sub.vertCount; ++k)
                                    {
                                        var v = GetDetailVertex(tile, sub.vertBase + k);
                                        if (tree.LeafNode($"{k}: {v:f3}").SelectedOrHovered)
                                            VisualizeVertex(v);
                                    }
                                }
                            }
                        }
                    }
                }

                tree.LeafNode($"链接 ({tile.data.header.maxLinkCount} 个上限)");
                tree.LeafNode($"包围体 ({tile.data.header.bvNodeCount} 个节点)");
                tree.LeafNode($"离网链接 ({tile.data.header.offMeshConCount} 个，起始于图元 #{tile.data.header.offMeshBase})");
            }
        }
    }

    private void DrawQuery()
    {
        using var nr = tree.Node("Detour 查询", query == null || query.GetNodePool().GetNodeCount() == 0);
        if (!nr.Opened)
            return;

        var i = 1;

        foreach (var n in query!.GetNodePool().AsEnumerable())
        {
            var queried = queryPath.Any(p => p == n.id);
            var node = tree.LeafNode
            (
                $"{i++}: {n.id:X}, 父节点={n.pidx}, 进入={n.pos}, 消耗={n.cost}, 总计={n.total}, 状态={n.state}, 标志={n.flags}",
                queried ?
                    0xff808000 :
                    0xffffffff
            );

            if (node.SelectedOrHovered || queried)
            {
                VisualizeRoughPolygon(n.id, true, node.SelectedOrHovered);
                VisualizeVertex(n.pos.ToSystem());
            }
        }
    }

    private EffectMesh.Data GetOrInitVisualizerRough
    (
        int tileIndex
    )
    {
        ref var tileCache = ref perTile[tileIndex];

        if (tileCache.VisuRough == null)
        {
            var primsPerPoly = navmesh.GetMaxVertsPerPoly() - 2;
            var tile         = navmesh.GetTile(tileIndex);
            tileCache.VisuRough = new(dd.RenderContext, tile.data.header.vertCount, tile.data.header.polyCount * primsPerPoly, (int)InstanceID.Count, false);
            using var builder = tileCache.VisuRough.Map(dd.RenderContext);

            var startTime = Stopwatch.GetTimestamp();

            AddDefaultInstances(builder, tileIndex);

            for (var i = 0; i < tile.data.header.vertCount; ++i)
                builder.AddVertex(GetVertex(tile, i));

            // one 'mesh' per polygon; by default, assign color based on tile index
            var startingPrimitive = 0;

            for (var i = 0; i < tile.data.header.polyCount; ++i)
            {
                var p = tile.data.polys[i];

                if (p.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION && p.vertCount >= 3)
                {
                    for (var j = 2; j < p.vertCount; ++j)
                        builder.AddTriangle(p.verts[0], p.verts[j], p.verts[j - 1]); // flipped for dx order
                    builder.AddMesh(0, startingPrimitive, p.vertCount - 2, 0, 1);
                    startingPrimitive += p.vertCount - 2;
                }
                else
                {
                    // add empty mesh to ensure indices are matching
                    builder.AddMesh(0, startingPrimitive, 0, 0, 0);
                }
            }

            dd.Log.Debug($"导航网格粗略可视化区块 #{tileIndex} 构建耗时：{Stopwatch.GetElapsedTime(startTime).TotalMilliseconds:f3}ms");
        }

        return tileCache.VisuRough;
    }

    private EffectMesh.Data GetOrInitVisualizerDetail
    (
        int tileIndex
    )
    {
        ref var tileCache = ref perTile[tileIndex];

        if (tileCache.VisuDetail == null)
        {
            var tile = navmesh.GetTile(tileIndex);
            tileCache.VisuDetail = new
            (
                dd.RenderContext,
                tile.data.header.vertCount + tile.data.header.detailVertCount,
                tile.data.header.detailTriCount,
                (int)InstanceID.Count,
                false
            );
            using var builder = tileCache.VisuDetail.Map(dd.RenderContext);

            AddDefaultInstances(builder, tileIndex);

            for (var i = 0; i < tile.data.header.vertCount; ++i)
                builder.AddVertex(GetVertex(tile, i));
            for (var i = 0; i < tile.data.header.detailVertCount; ++i)
                builder.AddVertex(GetDetailVertex(tile, i));

            // one 'mesh' per polygon; by default, assign color based on tile index
            var startingPrimitive = 0;

            for (var i = 0; i < tile.data.header.detailMeshCount; ++i)
            {
                var     poly = tile.data.polys[i];
                ref var sub  = ref tile.data.detailMeshes[i];

                for (var j = 0; j < sub.triCount; ++j)
                {
                    var offset  = (sub.triBase + j) * 4;
                    var v1Index = tile.data.detailTris[offset];
                    var v2Index = tile.data.detailTris[offset + 1];
                    var v3Index = tile.data.detailTris[offset + 2];
                    var v1 = v1Index < poly.vertCount ?
                                 poly.verts[v1Index] :
                                 tile.data.header.vertCount + tile.data.detailMeshes[poly.index].vertBase + v1Index - poly.vertCount;
                    var v2 = v2Index < poly.vertCount ?
                                 poly.verts[v2Index] :
                                 tile.data.header.vertCount + tile.data.detailMeshes[poly.index].vertBase + v2Index - poly.vertCount;
                    var v3 = v3Index < poly.vertCount ?
                                 poly.verts[v3Index] :
                                 tile.data.header.vertCount + tile.data.detailMeshes[poly.index].vertBase + v3Index - poly.vertCount;
                    builder.AddTriangle(v1, v3, v2); // flipped for dx order
                }

                builder.AddMesh(0, startingPrimitive, sub.triCount, 0, 1);
                startingPrimitive += sub.triCount;
            }
        }

        return tileCache.VisuDetail;
    }

    private EffectMesh.Data GetOrInitVisualizerDetailBatched
    (
        int tileIndex
    )
    {
        ref var tileCache = ref perTile[tileIndex];

        if (tileCache.VisuDetailBatched == null)
        {
            var tile           = navmesh.GetTile(tileIndex);
            var header         = tile.data.header;
            var instanceCounts = new int[(int)InstanceID.Count];

            for (var i = 0; i < header.detailMeshCount; ++i)
            {
                var instanceId = InstanceForPoly(tile.data.polys[i]);
                instanceCounts[(int)instanceId] += tile.data.detailMeshes[i].triCount;
            }

            tileCache.VisuDetailBatched = new
            (
                dd.RenderContext,
                header.vertCount + header.detailVertCount,
                header.detailTriCount,
                (int)InstanceID.Count,
                false
            );
            using var builder = tileCache.VisuDetailBatched.Map(dd.RenderContext);

            AddDefaultInstances(builder, tileIndex);

            for (var i = 0; i < header.vertCount; ++i)
                builder.AddVertex(GetVertex(tile, i));
            for (var i = 0; i < header.detailVertCount; ++i)
                builder.AddVertex(GetDetailVertex(tile, i));

            var startingPrimitive = 0;

            for (var instanceIndex = 0; instanceIndex < instanceCounts.Length; ++instanceIndex)
            {
                var primCount = instanceCounts[instanceIndex];
                if (primCount <= 0)
                    continue;

                var targetInstance = (InstanceID)instanceIndex;

                for (var i = 0; i < header.detailMeshCount; ++i)
                {
                    var poly = tile.data.polys[i];
                    if (InstanceForPoly(poly) != targetInstance)
                        continue;

                    ref var sub = ref tile.data.detailMeshes[i];

                    for (var j = 0; j < sub.triCount; ++j)
                    {
                        var offset = (sub.triBase + j) * 4;
                        var v1     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset]);
                        var v2     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset + 1]);
                        var v3     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset + 2]);
                        builder.AddTriangle(v1, v3, v2);
                    }
                }

                builder.AddMesh(0, startingPrimitive, primCount, instanceIndex, 1);
                startingPrimitive += primCount;
            }
        }

        return tileCache.VisuDetailBatched;
    }

    private EffectLine.Data? GetOrInitVisualizerDetailLines
    (
        int tileIndex
    )
    {
        ref var tileCache = ref perTile[tileIndex];

        if (tileCache.VisuDetailLines == null)
        {
            var tile   = navmesh.GetTile(tileIndex);
            var header = tile.data.header;
            var edges  = new Dictionary<long, bool>(header.detailTriCount * 2);

            for (var i = 0; i < header.detailMeshCount; ++i)
            {
                var     poly = tile.data.polys[i];
                ref var sub  = ref tile.data.detailMeshes[i];

                for (var j = 0; j < sub.triCount; ++j)
                {
                    var offset = (sub.triBase + j) * 4;
                    var v1     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset]);
                    var v2     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset + 1]);
                    var v3     = ResolveDetailVertexIndex(tile, poly, tile.data.detailTris[offset + 2]);
                    var flags  = tile.data.detailTris[offset + 3];

                    AddUniqueEdge(edges, v1, v2, (GetDetailTriEdgeFlags(flags, 0) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0);
                    AddUniqueEdge(edges, v2, v3, (GetDetailTriEdgeFlags(flags, 1) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0);
                    AddUniqueEdge(edges, v3, v1, (GetDetailTriEdgeFlags(flags, 2) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0);
                }
            }

            if (edges.Count == 0)
                return null;

            tileCache.VisuDetailLines = new(dd.RenderContext, edges.Count, false);
            using var builder = tileCache.VisuDetailLines.Map(dd.RenderContext);

            foreach (var (edgeKey, isBoundary) in edges)
            {
                var a = (int)(edgeKey >> 32);
                var b = (int)(uint)edgeKey;
                builder.AddLine
                (
                    GetCombinedDetailVertex(tile, a),
                    GetCombinedDetailVertex(tile, b),
                    isBoundary ?
                        ColLineBoundary :
                        ColLineInternal
                );
            }
        }

        return tileCache.VisuDetailLines;
    }

    private void VisualizeWithClosedList()
    {
        if (dd.EffectMesh == null)
            return;

        ref readonly var param = ref navmesh.GetParams();
        if (param.tileWidth <= 0f || param.tileHeight <= 0f)
            return;

        var playerPosition        = dd.WorldState.ReferencePosition;
        var maxHorizontalDistance = closedListRenderHorizontalDistance;
        var maxVerticalDistance   = closedListRenderVerticalDistance;
        var maxHorizontalDistSq   = maxHorizontalDistance * maxHorizontalDistance;

        var minTx = (int)MathF.Floor((playerPosition.X                         - maxHorizontalDistance - param.orig.X) / param.tileWidth);
        var maxTx = (int)MathF.Floor((playerPosition.X + maxHorizontalDistance - param.orig.X)                         / param.tileWidth);
        var minTy = (int)MathF.Floor((playerPosition.Z                         - maxHorizontalDistance - param.orig.Z) / param.tileHeight);
        var maxTy = (int)MathF.Floor((playerPosition.Z + maxHorizontalDistance - param.orig.Z)                         / param.tileHeight);

        visibleTileIndices.Clear();
        Span<int> tileBuffer = stackalloc int[32];

        for (var ty = minTy; ty <= maxTy; ++ty)
        {
            for (var tx = minTx; tx <= maxTx; ++tx)
            {
                var count = navmesh.GetTilesAt(tx, ty, tileBuffer, tileBuffer.Length);

                for (var i = 0; i < count; ++i)
                {
                    var tileIndex = tileBuffer[i];
                    var tile      = navmesh.GetTile(tileIndex);
                    if (tile.data == null)
                        continue;

                    var bmin = tile.data.header.bmin.ToSystem();
                    var bmax = tile.data.header.bmax.ToSystem();

                    if (!IsBoundsWithinDistance(playerPosition, bmin, bmax, maxHorizontalDistSq, maxVerticalDistance) ||
                        !dd.IsBoundsVisible(bmin, bmax))
                        continue;

                    visibleTileIndices.Add(tileIndex);
                }
            }
        }

        if (visibleTileIndices.Count == 0)
            return;

        dd.SetDistanceClip(playerPosition, maxHorizontalDistance, maxVerticalDistance);

        dd.EffectMesh.Bind(dd.RenderContext, false, false);
        foreach (var tileIndex in visibleTileIndices)
            GetOrInitVisualizerDetailBatched(tileIndex).DrawAll(dd.RenderContext);

        if (dd.EffectLine != null)
        {
            dd.EffectLine.Bind(dd.RenderContext);
            foreach (var tileIndex in visibleTileIndices)
                GetOrInitVisualizerDetailLines(tileIndex)?.Draw(dd.RenderContext);
        }

        if (query != null && query.GetNodePool().GetNodeCount() > 0)
        {
            dd.EffectMesh.Bind(dd.RenderContext, false, false);

            foreach (var tileIndex in visibleTileIndices)
            {
                var tile = navmesh.GetTile(tileIndex);
                VisualizeClosedListPolygonsForTile(tile);
            }
        }

        dd.ClearDistanceClip();
    }

    private void VisualizeClosedListPolygonsForTile
    (
        DtMeshTile tile
    )
    {
        if (query == null)
            return;

        EffectMesh.Data? visu = null;

        for (var i = 0; i < tile.data.header.detailMeshCount; ++i)
        {
            var poly    = tile.data.polys[i];
            var polyRef = EncodePolyId(tile.salt, tile.index, poly.index);
            if (!query.IsInClosedList(polyRef))
                continue;

            if (visu == null)
            {
                visu = GetOrInitVisualizerDetail(tile.index);
                visu.Bind(dd.RenderContext);
            }

            var mesh = visu.Meshes[poly.index] with
            {
                FirstInstance = (int)InstanceID.ClosedList
            };
            EffectMesh.Data.DrawManual(dd.RenderContext, mesh);
        }
    }

    private void VisualizeRoughPolygons
    (
        DtMeshTile tile,
        bool       colorByArea
    )
    {
        if (dd.EffectMesh == null)
            return;
        var visu = GetOrInitVisualizerRough(tile.index);
        dd.EffectMesh.Bind(dd.RenderContext, false, false);
        visu.Bind(dd.RenderContext);
        for (var i = 0; i < tile.data.header.polyCount; ++i)
            VisualizeRoughPolygon(tile, visu, tile.data.polys[i], colorByArea, false);
    }

    private void VisualizeRoughPolygon
    (
        DtMeshTile tile,
        DtPoly     poly,
        bool       colorByArea,
        bool       highlight = false
    )
    {
        if (dd.EffectMesh == null)
            return;
        var visu = GetOrInitVisualizerRough(tile.index);
        dd.EffectMesh.Bind(dd.RenderContext, false, false);
        visu.Bind(dd.RenderContext);
        VisualizeRoughPolygon(tile, visu, poly, colorByArea, highlight);
    }

    private void VisualizeRoughPolygon
    (
        long refs,
        bool colorByArea,
        bool highlight = false
    )
    {
        if (navmesh.GetTileAndPolyByRef(refs, out var tile, out var poly).Succeeded())
            VisualizeRoughPolygon(tile, poly, colorByArea, highlight);
    }

    // effect + data are expected to be already bound
    private void VisualizeRoughPolygon
    (
        DtMeshTile      tile,
        EffectMesh.Data visu,
        DtPoly          poly,
        bool            colorByArea,
        bool            highlight
    )
    {
        if (poly.GetPolyType() != DtPolyTypes.DT_POLYTYPE_OFFMESH_CONNECTION)
        {
            if (poly.vertCount < 3)
                return;
            // triangles
            var polyRef  = EncodePolyId(tile.salt, tile.index, poly.index);
            var instance = ResolveInstance(polyRef, poly, colorByArea);
            var mesh = visu.Meshes[poly.index] with
            {
                FirstInstance = (int)instance
            };
            EffectMesh.Data.DrawManual(dd.RenderContext, mesh);

            // edges
            var from = GetVertex(tile, poly.verts[0]);

            for (var i = 0; i < poly.vertCount; ++i)
            {
                var to = GetVertex
                (
                    tile,
                    poly.verts[i == poly.vertCount - 1 ?
                                   0 :
                                   i + 1]
                );
                var inner = poly.neis[i] != 0;
                var color = 0xd8403000;

                if (inner)
                {
                    color = 0x20403000;

                    if ((poly.neis[i] & DT_EXT_LINK) != 0)
                    {
                        var con = false;

                        for (var k = poly.firstLink; k != DT_NULL_LINK; k = tile.links[k].next)
                            if (tile.links[k].edge == i)
                            {
                                con = true;
                                break;
                            }

                        color = con ?
                                    0x30ffffffu :
                                    0x30000000u;
                    }
                }

                if (highlight)
                    color |= 0xff000000;
                dd.DrawWorldLine(from, to, color, highlight ? 3 : inner ? 1 : 2);
                from = to;
            }

            // vertices
            for (var i = 0; i < poly.vertCount; ++i)
                dd.DrawWorldPoint(GetVertex(tile, poly.verts[i]), 3, 0xff000000);
        }
        // TODO: ...
    }

    private void VisualizeDetailPolygons
    (
        DtMeshTile tile,
        bool       colorByArea
    )
    {
        if (dd.EffectMesh == null)
            return;

        dd.EffectMesh.Bind(dd.RenderContext, false, false);

        if (colorByArea)
            GetOrInitVisualizerDetailBatched(tile.index).DrawAll(dd.RenderContext);
        else
            GetOrInitVisualizerDetail(tile.index).DrawAll(dd.RenderContext);

        if (dd.EffectLine != null)
        {
            dd.EffectLine.Bind(dd.RenderContext);
            GetOrInitVisualizerDetailLines(tile.index)?.Draw(dd.RenderContext);
        }

        if (query != null && query.GetNodePool().GetNodeCount() > 0)
        {
            dd.EffectMesh.Bind(dd.RenderContext, false, false);
            VisualizeClosedListPolygonsForTile(tile);
        }

        for (var i = 0; i < tile.data.header.vertCount; ++i)
            dd.DrawWorldPointFilled(GetVertex(tile, i), 3, 0xff00ff00);
        for (var i = 0; i < tile.data.header.detailVertCount; ++i)
            dd.DrawWorldPointFilled(GetDetailVertex(tile, i), 2, 0xff0000ff);
    }

    private void VisualizeDetailSubmesh
    (
        DtMeshTile tile,
        int        index,
        bool       colorByArea
    )
    {
        if (dd.EffectMesh == null)
            return;
        var     poly = tile.data.polys[index];
        ref var sub  = ref tile.data.detailMeshes[poly.index];

        var visu = GetOrInitVisualizerDetail(tile.index);
        dd.EffectMesh.Bind(dd.RenderContext, false, false);
        visu.Bind(dd.RenderContext);
        VisualizeDetailSubmeshWithEdges(tile, visu, poly, colorByArea, true);

        // vertices
        for (var i = 0; i < poly.vertCount; ++i)
            dd.DrawWorldPointFilled(GetVertex(tile, poly.verts[i]), 3, 0xff00ff00);
        for (var i = 0; i < sub.vertCount; ++i)
            dd.DrawWorldPointFilled(GetDetailVertex(tile, sub.vertBase + i), 2, 0xff0000ff);
    }

    private void VisualizeDetailSubmeshWithEdges
    (
        DtMeshTile      tile,
        EffectMesh.Data visu,
        DtPoly          poly,
        bool            colorByArea,
        bool            highlight
    )
    {
        // triangles
        var polyRef  = EncodePolyId(tile.salt, tile.index, poly.index);
        var instance = ResolveInstance(polyRef, poly, colorByArea);
        var mesh = visu.Meshes[poly.index] with
        {
            FirstInstance = (int)instance
        };
        EffectMesh.Data.DrawManual(dd.RenderContext, mesh);

        // edges
        ref var sub = ref tile.data.detailMeshes[poly.index];
        var color = highlight ?
                        0xff000000 :
                        0x80000000;

        for (var i = 0; i < sub.triCount; ++i)
        {
            var offset  = (sub.triBase + i) * 4;
            var v1Index = tile.data.detailTris[offset];
            var v2Index = tile.data.detailTris[offset + 1];
            var v3Index = tile.data.detailTris[offset + 2];
            var flags   = tile.data.detailTris[offset + 3];
            var v1      = GetDetailVertex(tile, poly, v1Index);
            var v2      = GetDetailVertex(tile, poly, v2Index);
            var v3      = GetDetailVertex(tile, poly, v3Index);
            dd.DrawWorldLine
            (
                v1,
                v2,
                color,
                (GetDetailTriEdgeFlags(flags, 0) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0 ?
                    2 :
                    1
            );
            dd.DrawWorldLine
            (
                v2,
                v3,
                color,
                (GetDetailTriEdgeFlags(flags, 1) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0 ?
                    2 :
                    1
            );
            dd.DrawWorldLine
            (
                v3,
                v1,
                color,
                (GetDetailTriEdgeFlags(flags, 2) & DtDetailTriEdgeFlags.DT_DETAIL_EDGE_BOUNDARY) != 0 ?
                    2 :
                    1
            );
        }
    }

    private static void AddDefaultInstances
    (
        EffectMesh.Data.Builder builder,
        int                     tileIndex
    )
    {
        builder.AddInstance(new(Matrix4x3.Identity, IntColor(tileIndex, 0.75f)));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaNull));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaGround));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaClimb));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaJump));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaManual));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaShortcut));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaTeleport));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaClientPath));
        builder.AddInstance(new(Matrix4x3.Identity, ColAreaUnreachable));
        builder.AddInstance(new(Matrix4x3.Identity, ColClosedList));
    }

    private static void AddUniqueEdge
    (
        Dictionary<long, bool> edges,
        int                    v1,
        int                    v2,
        bool                   isBoundary
    )
    {
        var min = Math.Min(v1, v2);
        var max = Math.Max(v1, v2);
        var key = ((long)min << 32) | (uint)max;

        if (edges.TryGetValue(key, out var existing))
        {
            if (isBoundary && !existing)
                edges[key] = true;
            return;
        }

        edges[key] = isBoundary;
    }

    private static int ResolveDetailVertexIndex
    (
        DtMeshTile tile,
        DtPoly     poly,
        int        localIndex
    ) => localIndex < poly.vertCount ?
             poly.verts[localIndex] :
             tile.data.header.vertCount + tile.data.detailMeshes[poly.index].vertBase + localIndex - poly.vertCount;

    private static Vector3 GetCombinedDetailVertex
    (
        DtMeshTile tile,
        int        index
    ) => index < tile.data.header.vertCount ?
             GetVertex(tile, index) :
             GetDetailVertex(tile, index - tile.data.header.vertCount);

    private static bool IsBoundsWithinDistance
    (
        Vector3 position,
        Vector3 min,
        Vector3 max,
        float   maxHorizontalDistSq,
        float   maxVerticalDistance
    )
    {
        if (position.Y < min.Y - maxVerticalDistance || position.Y > max.Y + maxVerticalDistance)
            return false;

        var dx = MathF.Max(0f, MathF.Max(min.X - position.X, position.X - max.X));
        var dz = MathF.Max(0f, MathF.Max(min.Z - position.Z, position.Z - max.Z));
        return (dx * dx) + (dz * dz) <= maxHorizontalDistSq;
    }

    private InstanceID ResolveInstance
    (
        long   polyRef,
        DtPoly poly,
        bool   colorByArea
    )
    {
        if (query != null && query.IsInClosedList(polyRef))
            return InstanceID.ClosedList;

        return colorByArea ?
                   InstanceForPoly(poly) :
                   InstanceID.Tile;
    }

    private void VisualizeTriangle
    (
        Vector3 v1,
        Vector3 v2,
        Vector3 v3,
        uint    color,
        int     thickness
    )
    {
        dd.DrawWorldLine(v1, v2, color, thickness);
        dd.DrawWorldLine(v2, v3, color, thickness);
        dd.DrawWorldLine(v3, v1, color, thickness);
    }

    private void VisualizeVertex
    (
        Vector3 v
    ) => dd.DrawWorldPoint(v, 5, 0xff0000ff, 2);

    private static InstanceID InstanceForPoly
    (
        DtPoly poly
    ) => (poly.flags & (int)NavmeshPolyFlags.Unreachable) != 0 ?
             InstanceID.AreaUnreachable :
             InstanceForArea((NavmeshArea)poly.GetArea());

    private bool TryGetPolyFlags
    (
        long    polyRef,
        out int flags
    ) => navmesh.GetPolyFlags(polyRef, out flags).Succeeded();

    private static InstanceID InstanceForArea
    (
        NavmeshArea area
    ) => area switch
    {
        NavmeshArea.Null                => InstanceID.AreaNull,
        NavmeshArea.Ground              => InstanceID.AreaGround,
        NavmeshArea.GeneratedDropDown   => InstanceID.AreaClimb,
        NavmeshArea.GeneratedUpwardJump => InstanceID.AreaJump,
        NavmeshArea.ManualOffMesh       => InstanceID.AreaManual,
        NavmeshArea.Shortcut            => InstanceID.AreaShortcut,
        NavmeshArea.Teleport            => InstanceID.AreaTeleport,
        NavmeshArea.ClientPath          => InstanceID.AreaClientPath,
        _                               => InstanceID.AreaGround
    };

    private static Vector3 GetVertex
    (
        DtMeshTile tile,
        int        i
    ) => new(tile.data.verts[i * 3], tile.data.verts[(i * 3) + 1], tile.data.verts[(i * 3) + 2]);

    private static Vector3 GetDetailVertex
    (
        DtMeshTile tile,
        int        i
    ) => new(tile.data.detailVerts[i * 3], tile.data.detailVerts[(i * 3) + 1], tile.data.detailVerts[(i * 3) + 2]);

    private static Vector3 GetDetailVertex
    (
        DtMeshTile tile,
        DtPoly     poly,
        int        localIndex
    ) => localIndex < poly.vertCount ?
             GetVertex(tile, poly.verts[localIndex]) :
             GetDetailVertex
             (
                 tile,
                 tile.data.detailMeshes[poly.index].vertBase +
                 localIndex -
                 poly.vertCount
             );
}
