using System.Numerics;
using DotRecast.Detour;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Data;
using Navex.Core.Extensions;
using Navex.UI.Debug.Common;
using Navex.UI.Debug.Common.Components;

namespace Navex.UI.Debug.Mesh;

public sealed class DebugLinks
(
    LogicalLinkSet linkSet,
    DtNavMesh?     navMesh,
    DebugDrawer    dd
)
{
    private readonly record struct OffMeshLinkEntry
    (
        Vector3         Start,
        Vector3         End,
        LogicalLinkKind Kind,
        bool            Bidirectional
    );

    private readonly UITree tree = new();

    private readonly OffMeshLinkEntry[] offMeshLinks = ExtractOffMeshLinks(navMesh);

    public void DrawOverlay
    (
        bool  showDrop,
        bool  showJump,
        bool  showShortcut,
        bool  showTeleport,
        bool  showClientPath,
        bool  showGimmickJump,
        float horizontalDistance,
        float verticalDistance
    )
    {
        foreach (var link in linkSet.Links)
        {
            if (IsVisible(link.Kind, showDrop, showJump, showShortcut, showTeleport, showClientPath, showGimmickJump))
                DrawLink(link.Start, link.End, LinkColor(link.Kind), link.Bidirectional);
        }

        if (offMeshLinks.Length == 0)
            return;

        var origin  = dd.Origin;
        var maxHDsq = horizontalDistance * horizontalDistance;

        foreach (var link in offMeshLinks)
        {
            if (!IsVisible(link.Kind, showDrop, showJump, showShortcut, showTeleport, showClientPath, showGimmickJump))
                continue;

            var midX = (link.Start.X + link.End.X) * 0.5f;
            var midY = (link.Start.Y + link.End.Y) * 0.5f;
            var midZ = (link.Start.Z + link.End.Z) * 0.5f;
            var dx   = midX - origin.X;
            var dz   = midZ - origin.Z;

            if ((dx * dx) + (dz * dz)      > maxHDsq ||
                MathF.Abs(midY - origin.Y) > verticalDistance)
                continue;

            DrawLink(link.Start, link.End, LinkColor(link.Kind), link.Bidirectional);
        }
    }

    public void Draw()
    {
        using var n = tree.Node($"逻辑连接 ({linkSet.Count})###links", linkSet.Count == 0);

        if (n.SelectedOrHovered)
        {
            foreach (var link in linkSet.Links)
                DrawLink(link.Start, link.End, LinkColor(link.Kind), link.Bidirectional);
        }

        if (n.Opened)
        {
            for (var i = 0; i < linkSet.Count; ++i)
            {
                var       link = linkSet.Links[i];
                using var nt   = tree.Node($"{DescribeLink(link)}###link{i}", true);

                if (nt.SelectedOrHovered)
                    DrawLink(link.Start, link.End, LinkColor(link.Kind), link.Bidirectional);
            }
        }
    }

    private static bool IsVisible
    (
        LogicalLinkKind kind,
        bool            showDrop,
        bool            showJump,
        bool            showShortcut,
        bool            showTeleport,
        bool            showClientPath,
        bool            showGimmickJump
    ) =>
        kind switch
        {
            LogicalLinkKind.Drop        => showDrop,
            LogicalLinkKind.Jump        => showJump,
            LogicalLinkKind.Shortcut    => showShortcut,
            LogicalLinkKind.Teleport    => showTeleport,
            LogicalLinkKind.ClientPath  => showClientPath,
            LogicalLinkKind.GimmickJump => showGimmickJump,
            _                           => true
        };

    private static OffMeshLinkEntry[] ExtractOffMeshLinks
    (
        DtNavMesh? navMesh
    )
    {
        if (navMesh == null)
            return [];

        var maxTiles = navMesh.GetMaxTiles();
        var results  = new List<OffMeshLinkEntry>();

        for (var i = 0; i < maxTiles; ++i)
        {
            var tile = navMesh.GetTile(i);

            if (tile.data?.offMeshCons == null)
                continue;

            var conCount = tile.data.header.offMeshConCount;

            for (var j = 0; j < conCount; ++j)
            {
                ref readonly var con  = ref tile.data.offMeshCons[j];
                var              poly = tile.data.polys[con.poly];
                var kind = (NavmeshArea)poly.GetArea() switch
                {
                    NavmeshArea.GeneratedDropDown   => LogicalLinkKind.Drop,
                    NavmeshArea.GeneratedUpwardJump => LogicalLinkKind.Jump,
                    NavmeshArea.Teleport            => LogicalLinkKind.Teleport,
                    NavmeshArea.ClientPath          => LogicalLinkKind.ClientPath,
                    _                               => LogicalLinkKind.Shortcut
                };

                results.Add
                (
                    new
                    (
                        con.pos[0].ToSystem(),
                        con.pos[1].ToSystem(),
                        kind,
                        (con.flags & DtDetour.DT_OFFMESH_CON_BIDIR) != 0
                    )
                );
            }
        }

        return [.. results];
    }

    private void DrawLink
    (
        Vector3 from,
        Vector3 to,
        uint    color,
        bool    bidirectional
    )
    {
        dd.DrawWorldPointFilled(from, 5, color);
        dd.DrawWorldPointFilled(to,   5, color);
        dd.DrawWorldLine(from, to, color, 2);
        dd.DrawWorldArrowPoint(to, from, 40, color, 2);

        if (bidirectional)
            dd.DrawWorldArrowPoint(from, to, 40, color, 2);
    }

    private static string DescribeLink
    (
        LogicalLink link
    ) =>
        $"{link.Kind}: {link.Start} -> {link.End}，双向 = {(link.Bidirectional ? "是" : "否")}，ID = {link.ID}，距离系数 = {link.DistanceScale:f2}，固定代价 = {link.FixedPenalty:f2}";

    private static uint LinkColor
    (
        LogicalLinkKind kind
    ) =>
        kind switch
        {
            LogicalLinkKind.Drop        => 0xFF2ECC71,
            LogicalLinkKind.Jump        => 0xFF3498DB,
            LogicalLinkKind.Shortcut    => 0xFF1ABC9C,
            LogicalLinkKind.Teleport    => 0xFFE74C3C,
            LogicalLinkKind.ClientPath  => 0xFF9B59B6,
            LogicalLinkKind.GimmickJump => 0xFFF39C12,
            _                           => 0xFFFFFFFF
        };
}
