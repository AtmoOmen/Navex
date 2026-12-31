using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Navex.Core.Data;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Conditions;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;
using Navex.Game.Scene.Links.Specs;

namespace Navex.Game.Scene.Links.Providers;

public sealed class ExitRangeLinkProvider : ISceneLinkProvider
{
    public unsafe void Collect
    (
        SceneLinkCollectContext   context,
        List<SceneLinkDescriptor> output
    )
    {
        var exitRanges = context.Layout->InstancesByType.FindPtr(InstanceType.ExitRange);

        if (exitRanges == null)
            return;

        var popPositions = context.GetInstancePositions(InstanceType.PopRange);

        foreach (var (key, entry) in *exitRanges)
        {
            var cast = (ExitRangeLayoutInstance*)entry.Value;

            if (cast->ExitType       != ExitRangeType.Invisible ||
                cast->TerritoryType  != 0                       ||
                cast->DestInstanceId == 0                       ||
                cast->Collider       == null                    ||
                !popPositions.TryGetValue(cast->DestInstanceId, out var destPos))
                continue;

            var rawPos          = entry.Value->GetTransformImpl()->Translation;
            var trigger         = LayoutTriggerVolume.FromInstance(InstanceType.ExitRange, key, entry.Value, rawPos);
            var startPos        = trigger.ComputePlanningAnchor(false);
            var restrictionType = *(ushort*)((byte*)cast + 0x9C);

            ILinkCondition? condition = restrictionType switch
            {
                1      => DiveUnlockedLinkCondition.Instance,
                3 or 4 => LalafellOnlyLinkCondition.Instance,
                _      => null
            };

            output.Add
            (
                new
                (
                    $"exitrange:{key:X}",
                    startPos,
                    destPos,
                    LogicalLinkKind.Teleport,
                    NavigationDomainMask.All,
                    false,
                    0f,
                    DEFAULT_FIXED_PENALTY,
                    condition,
                    new EnterPointTransferSpec(trigger, TransferTransitionKind.Warp)
                )
            );
        }
    }

    #region 常量

    private const float DEFAULT_FIXED_PENALTY = 0.5f;

    #endregion
}
