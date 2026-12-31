using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Lumina.Excel.Sheets;
using Navex.Core.Data;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Conditions;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;
using Navex.Game.Scene.Links.Specs;

namespace Navex.Game.Scene.Links.Providers;

public sealed class ClientPathLinkProvider : ISceneLinkProvider
{
    public unsafe void Collect
    (
        SceneLinkCollectContext   context,
        List<SceneLinkDescriptor> output
    )
    {
        var clientPathMap = context.Layout->InstancesByType.FindPtr(InstanceType.ClientPath);

        if (clientPathMap        == null ||
            clientPathMap->Count == 0)
            return;

        var eventRangeMap = context.Layout->InstancesByType.FindPtr(InstanceType.EventRange);
        var popRangeMap   = context.Layout->InstancesByType.FindPtr(InstanceType.PopRange);

        if (eventRangeMap        == null ||
            eventRangeMap->Count == 0    ||
            popRangeMap          == null ||
            popRangeMap->Count   == 0)
            return;

        var pathSheet = context.WorldState.GetLuminaSheet<EventMountGimmickPathMove>();

        if (pathSheet == null)
            return;

        var conditionSheet      = context.WorldState.GetLuminaSheet<EventExtraConditionSet>();
        var eventRanges         = context.GetInstances(InstanceType.EventRange);
        var clientPathPositions = context.GetInstancePositions(InstanceType.ClientPath);
        var popRangePositions   = context.GetInstancePositions(InstanceType.PopRange);

        foreach (var row in pathSheet)
        {
            if (row.Unknown0 <= 0 ||
                row.Unknown1 <= 0 ||
                row.Unknown3 <= 0 ||
                row.Unknown5 != 0 ||
                row.Unknown7)
                continue;

            if (!eventRanges.TryGetValue((uint)row.Unknown0, out var eventRange)            ||
                !clientPathPositions.TryGetValue((uint)row.Unknown1, out var clientPathPos) ||
                !popRangePositions.TryGetValue((uint)row.Unknown3, out var popPos))
                continue;

            ILinkCondition? condition = null;

            if (row.Unknown4 != 0)
            {
                if (conditionSheet?.GetRowOrDefault(row.Unknown4) is not { } cond)
                    continue;

                if (cond.Unknown1 != 0)
                    condition = new WKSDevGradeLinkCondition(cond.Unknown1, cond.Unknown0);
            }

            var eventRangePos = eventRange.Position;
            var forward       = clientPathPos - eventRangePos;
            forward.Y = 0f;

            var forwardDir = forward.LengthSquared() > 1e-4f ?
                                 Vector3.Normalize(forward) :
                                 Vector3.Zero;
            var trigger = LayoutTriggerVolume.FromInstance(InstanceType.EventRange, eventRange.LayoutKey, eventRange.Instance, eventRangePos);
            var spec    = new DirectionalCrossTransferSpec(trigger, eventRangePos, forwardDir, TransferTransitionKind.ClientPath);

            output.Add
            (
                new
                (
                    $"clientpath:{row.RowId}",
                    spec.ComputeApproachPoint(),
                    popPos,
                    LogicalLinkKind.ClientPath,
                    NavigationDomainMask.Ground,
                    false,
                    0f,
                    DEFAULT_FIXED_PENALTY,
                    condition,
                    spec
                )
            );
        }
    }

    #region 常量

    private const float DEFAULT_FIXED_PENALTY = 0.5f;

    #endregion
}
