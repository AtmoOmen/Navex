using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Lumina.Excel.Sheets;
using Navex.Core.Data;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Conditions;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;
using Navex.Game.Scene.Links.Specs;
using Navex.Game.Scene.Links.Utils;

namespace Navex.Game.Scene.Links.Providers;

public sealed class GimmickPathLinkProvider : ISceneLinkProvider
{
    public unsafe void Collect
    (
        SceneLinkCollectContext   context,
        List<SceneLinkDescriptor> output
    )
    {
        var eventRangeMap = context.Layout->InstancesByType.FindPtr(InstanceType.EventRange);
        var clientPathMap = context.Layout->InstancesByType.FindPtr(InstanceType.ClientPath);
        var popRangeMap   = context.Layout->InstancesByType.FindPtr(InstanceType.PopRange);

        if (eventRangeMap        == null ||
            eventRangeMap->Count == 0    ||
            clientPathMap        == null ||
            clientPathMap->Count == 0    ||
            popRangeMap          == null ||
            popRangeMap->Count   == 0)
            return;

        var sheet = context.WorldState.GetLuminaSheet<EventGimmickPathMove>();

        if (sheet == null)
            return;

        var eventRanges = context.GetInstances(InstanceType.EventRange);

        foreach (var row in sheet)
        {
            if (row.EventRange == 0 ||
                !eventRanges.TryGetValue(row.EventRange, out var eventRange))
                continue;

            var layerPaths = context.GetInstancesInLayer(InstanceType.ClientPath, eventRange.LayerKey);

            if (!TryMatchClientPathEnd(eventRange.Position, layerPaths, out var pathEndPos))
                continue;

            var layerPops = context.GetInstancesInLayer(InstanceType.PopRange, eventRange.LayerKey);

            if (!TryMatchPopRange(pathEndPos, layerPops, out var popPos))
                continue;

            ILinkCondition? condition = row.Unknown1 != 0 || row.Unknown2 != 0 ?
                                            new EventGimmickPathMoveLinkCondition(row.RowId) :
                                            null;

            var trigger  = LayoutTriggerVolume.FromInstance(InstanceType.EventRange, eventRange.LayoutKey, eventRange.Instance, eventRange.Position);
            var startPos = trigger.ComputePlanningAnchor(true);

            output.Add
            (
                new
                (
                    $"gimmickpath:{row.RowId}",
                    startPos,
                    popPos,
                    LogicalLinkKind.ClientPath,
                    NavigationDomainMask.Ground,
                    false,
                    0f,
                    DEFAULT_FIXED_PENALTY,
                    condition,
                    new EnterPointTransferSpec(trigger, TransferTransitionKind.ClientPath)
                )
            );
        }
    }

    private static unsafe bool TryMatchClientPathEnd
    (
        Vector3                                 eventRangePos,
        IReadOnlyList<SceneLayoutInstanceEntry> candidates,
        out Vector3                             matchedEnd
    )
    {
        matchedEnd = default;
        var bestDistSq = float.MaxValue;

        foreach (var candidate in candidates)
        {
            var path = (PathLayoutInstance*)candidate.Instance;

            if (!ClientPathGeometry.TryGetEndpoints(path, out var start, out var end))
                continue;

            var dy = MathF.Abs(start.Y - eventRangePos.Y);

            if (dy > START_MATCH_MAX_DY)
                continue;

            var dx      = start.X   - eventRangePos.X;
            var dz      = start.Z   - eventRangePos.Z;
            var horizSq = (dx * dx) + (dz * dz);

            if (horizSq > START_MATCH_MAX_HORIZ_SQ ||
                horizSq >= bestDistSq)
                continue;

            bestDistSq = horizSq;
            matchedEnd = end;
        }

        return bestDistSq < float.MaxValue;
    }

    private static bool TryMatchPopRange
    (
        Vector3                                 pathEndPos,
        IReadOnlyList<SceneLayoutInstanceEntry> candidates,
        out Vector3                             matchedPopPos
    )
    {
        matchedPopPos = default;
        var bestDistSq = END_MATCH_MAX_DIST_SQ;
        var found      = false;

        foreach (var candidate in candidates)
        {
            var pos    = candidate.Position;
            var distSq = Vector3.DistanceSquared(pathEndPos, pos);

            if (distSq > bestDistSq)
                continue;

            bestDistSq    = distSq;
            matchedPopPos = pos;
            found         = true;
        }

        return found;
    }

    #region 常量

    private const float DEFAULT_FIXED_PENALTY = 0.5f;

    private const float START_MATCH_MAX_HORIZ_SQ = 1.5f * 1.5f;

    private const float START_MATCH_MAX_DY = 2.0f;

    private const float END_MATCH_MAX_DIST_SQ = 8.0f * 8.0f;

    #endregion
}
