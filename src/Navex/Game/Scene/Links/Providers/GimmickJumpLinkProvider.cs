using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Lumina.Excel.Sheets;
using Navex.Core.Data;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;
using Navex.Game.Scene.Links.Specs;

namespace Navex.Game.Scene.Links.Providers;

public sealed class GimmickJumpLinkProvider : ISceneLinkProvider
{
    private readonly record struct GimmickJumpRectEntry
    (
        uint RowID,
        uint EventRangeKey,
        uint PopRangeKey
    );

    private GimmickJumpRectEntry[]? cachedEntries;

    public unsafe void Collect
    (
        SceneLinkCollectContext   context,
        List<SceneLinkDescriptor> output
    )
    {
        var eventRangeMap = context.Layout->InstancesByType.FindPtr(InstanceType.EventRange);
        var popRangeMap   = context.Layout->InstancesByType.FindPtr(InstanceType.PopRange);

        if (eventRangeMap        == null ||
            eventRangeMap->Count == 0    ||
            popRangeMap          == null ||
            popRangeMap->Count   == 0)
            return;

        var entries = GetOrBuildEntries(context.WorldState);

        if (entries.Length == 0)
            return;

        var eventRanges       = context.GetInstances(InstanceType.EventRange);
        var popRangePositions = context.GetInstancePositions(InstanceType.PopRange);

        foreach (var entry in entries)
        {
            if (!eventRanges.TryGetValue(entry.EventRangeKey, out var eventRange) ||
                !popRangePositions.TryGetValue(entry.PopRangeKey, out var endPos))
                continue;

            var trigger  = LayoutTriggerVolume.FromInstance(InstanceType.EventRange, eventRange.LayoutKey, eventRange.Instance, eventRange.Position);
            var startPos = trigger.ComputePlanningAnchor(false);

            output.Add
            (
                new
                (
                    $"gimmickjump:{entry.RowID}",
                    startPos,
                    endPos,
                    LogicalLinkKind.GimmickJump,
                    NavigationDomainMask.All,
                    false,
                    0f,
                    DEFAULT_FIXED_PENALTY,
                    null,
                    new EnterPointTransferSpec(trigger, TransferTransitionKind.GimmickJump)
                )
            );
        }
    }

    private GimmickJumpRectEntry[] GetOrBuildEntries
    (
        GameWorldState worldState
    )
    {
        if (cachedEntries != null)
            return cachedEntries;

        var rectSheet = worldState.GetLuminaSheet<GimmickRect>();
        var jumpSheet = worldState.GetLuminaSheet<GimmickJump>();

        if (rectSheet == null ||
            jumpSheet == null)
            return [];

        var entries = new List<GimmickJumpRectEntry>();

        foreach (var rect in rectSheet)
        {
            if (rect.TriggerIn != TRIGGER_IN_JUMP ||
                rect.LayoutID  == 0)
                continue;

            var jumpRowID  = rect.Params[0];
            var destPopKey = rect.Params[1];

            if (jumpRowID  == 0 ||
                destPopKey == 0)
                continue;

            if (jumpSheet.GetRowOrDefault(jumpRowID) is not { } jump ||
                jump.StartClient                                     ||
                jump.FallDamage > 0)
                continue;

            entries.Add(new(rect.RowId, rect.LayoutID, destPopKey));
        }

        cachedEntries = [.. entries];
        return cachedEntries;
    }

    #region 常量

    private const byte TRIGGER_IN_JUMP = 8;

    private const float DEFAULT_FIXED_PENALTY = 0.5f;

    #endregion
}
