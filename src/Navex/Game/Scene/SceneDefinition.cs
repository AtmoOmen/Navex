using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Lumina.Excel.Sheets;
using Navex.Core.Data;

namespace Navex.Game.Scene;

public class SceneDefinition
{
    public uint TerritoryID;
    public uint TerritoryIntendedUse;
    public uint TerritoryContentFinderConditionID;
    public uint ContentsFinderConditionID;
    public SortedSet<uint> FestivalLayers = [];
    public List<uint> ZoneSGs = [];
    public List<string> Terrains = [];
    public Dictionary<uint, (Transform transform, Vector3 bbMin, Vector3 bbMax)> AnalyticShapes = new(); // key = crc; used by bgparts
    public Dictionary<uint, string> MeshPaths = new(); // key = crc, value = pcb path; used by all colliders
    public List<(ulong key, Transform transform, uint crc, ulong matId, ulong matMask, bool analytic)> BgParts = [];
    public List<(ulong key, Transform transform, uint crc, ulong matId, ulong matMask, ColliderType type)> Colliders = [];
    public List<(ulong key, Transform transform)> ExitRanges = [];
    public List<SceneTeleportLink> IntraZoneTeleports = [];
    public List<SceneClientPathLink> IntraZoneClientPaths = [];

    public unsafe void FillFromActiveLayout
    (
        GameLayoutService layoutService,
        GameWorldState    worldState
    )
    {
        FillFromLayout(LayoutWorld.Instance()->GlobalLayout, layoutService, worldState);
        FillFromLayout(LayoutWorld.Instance()->ActiveLayout, layoutService, worldState);
    }

    public unsafe void FillMetadataFromActiveLayout
    (
        GameLayoutService layoutService,
        GameWorldState    worldState
    )
    {
        FillMetadataFromLayout(LayoutWorld.Instance()->GlobalLayout, layoutService, worldState);
        FillMetadataFromLayout(LayoutWorld.Instance()->ActiveLayout, layoutService, worldState);
    }

    public unsafe void FillMetadataFromLayout
    (
        LayoutManager*    layout,
        GameLayoutService layoutService,
        GameWorldState    worldState
    )
    {
        if (layout            == null ||
            layout->InitState != 7    ||
            layout->FestivalStatus is > 0 and < 5)
            return;

        FillCommonMetadata(layout, layoutService, worldState);
        FillExitAndTeleportRanges(layout, false);
        FillClientPaths(layout, worldState);
    }

    public unsafe void FillFromLayout
    (
        LayoutManager*    layout,
        GameLayoutService layoutService,
        GameWorldState    worldState
    )
    {
        if (layout            == null ||
            layout->InitState != 7    ||
            layout->FestivalStatus is > 0 and < 5)
            return;

        FillCommonMetadata(layout, layoutService, worldState);

        var isDeepDungeon     = TerritoryIntendedUse == 31;
        var passableInstances = CollectPassableInstances(layout);

        foreach (var (k, v) in layout->CrcToAnalyticShapeData)
            AnalyticShapes[k.Key] = (v.Transform, v.BoundsMin, v.BoundsMax);

        foreach (var (_, v) in layout->Terrains)
            Terrains.Add($"{v.Value->PathString}/collision");

        var bgParts = layout->InstancesByType.FindPtr(InstanceType.BgPart);

        if (bgParts != null)
        {
            foreach (var (k, v) in *bgParts)
            {
                var cast = (BgPartsLayoutInstance*)v.Value;
                if (passableInstances.Contains((nint)cast))
                    continue;

                if (!isDeepDungeon &&
                    (cast->Flags3 & 0x10) == 0)
                    continue;

                if (cast->AnalyticShapeDataCrc != 0)
                {
                    BgParts.Add
                    (
                        (k, *v.Value->GetTransformImpl(), cast->AnalyticShapeDataCrc, ((ulong)cast->CollisionMaterialIdHigh << 32) | cast->CollisionMaterialIdLow,
                            ((ulong)cast->CollisionMaterialMaskHigh << 32) | cast->CollisionMaterialMaskLow, true)
                    );
                }
                else if (cast->CollisionMeshPathCrc != 0)
                {
                    if (!MeshPaths.ContainsKey(cast->CollisionMeshPathCrc))
                        MeshPaths[cast->CollisionMeshPathCrc] = GameLayoutService.ReadString(layout->CrcToPath.FindPtr(cast->CollisionMeshPathCrc));
                    BgParts.Add
                    (
                        (k, *v.Value->GetTransformImpl(), cast->CollisionMeshPathCrc, ((ulong)cast->CollisionMaterialIdHigh << 32) | cast->CollisionMaterialIdLow,
                            ((ulong)cast->CollisionMaterialMaskHigh << 32) | cast->CollisionMaterialMaskLow, false)
                    );
                }
            }
        }

        var colliders = layout->InstancesByType.FindPtr(InstanceType.CollisionBox);

        if (colliders != null)
        {
            foreach (var (k, v) in *colliders)
            {
                var cast = (CollisionBoxLayoutInstance*)v.Value;
                if (passableInstances.Contains((nint)cast))
                    continue;

                if ((cast->Flags3 & 0x10) == 0)
                    continue;

                if (cast->PcbPathCrc != 0 && !MeshPaths.ContainsKey(cast->PcbPathCrc))
                    MeshPaths[cast->PcbPathCrc] = GameLayoutService.ReadString(layout->CrcToPath.FindPtr(cast->PcbPathCrc));
                Colliders.Add
                (
                    (k, cast->Transform, cast->PcbPathCrc, ((ulong)cast->MaterialIdHigh << 32) | cast->MaterialIdLow,
                        ((ulong)cast->MaterialMaskHigh                                  << 32) | cast->MaterialMaskLow, cast->TriggerBoxLayoutInstance.Type)
                );
            }
        }

        FillExitAndTeleportRanges(layout, true);
        FillClientPaths(layout, worldState);
    }

    private unsafe void FillCommonMetadata
    (
        LayoutManager*    layout,
        GameLayoutService layoutService,
        GameWorldState    worldState
    )
    {
        var filter = GameLayoutService.FindFilter(layout);
        TerritoryID = filter != null ?
                          filter->TerritoryTypeId :
                          layout->TerritoryTypeId;
        ContentsFinderConditionID = filter != null ?
                                        filter->CfcId :
                                        layout->CfcId;
        ZoneSGs.AddRange(layoutService.GetZoneSharedGroupsEnabled(TerritoryID));

        var territoryRow = worldState.GetLuminaRow<TerritoryType>(TerritoryID);
        TerritoryIntendedUse              = territoryRow?.TerritoryIntendedUse.RowId   ?? 0;
        TerritoryContentFinderConditionID = territoryRow?.ContentFinderCondition.RowId ?? 0;

        foreach (var (_, v) in layout->Layers)
        {
            if (v.Value->FestivalId != 0)
                FestivalLayers.Add(((uint)v.Value->FestivalSubId << 16) | v.Value->FestivalId);
        }
    }

    private unsafe void FillExitAndTeleportRanges
    (
        LayoutManager* layout,
        bool           includeZoneLines
    )
    {
        var exitRanges = layout->InstancesByType.FindPtr(InstanceType.ExitRange);

        if (exitRanges == null)
            return;

        var popPositions = CollectInstancePositions(layout, InstanceType.PopRange);

        foreach (var (k, v) in *exitRanges)
        {
            var cast      = (ExitRangeLayoutInstance*)v.Value;
            var transform = *v.Value->GetTransformImpl();

            switch (cast->ExitType)
            {
                case ExitRangeType.ZoneLine when includeZoneLines:
                    ExitRanges.Add((k, transform));
                    break;
                case ExitRangeType.Invisible
                    when cast->TerritoryType  == 0    &&
                         cast->DestInstanceId != 0    &&
                         cast->Collider       != null &&
                         popPositions.TryGetValue(cast->DestInstanceId, out var destPos):
                {
                    var restrictionType = *(ushort*)((byte*)cast + 0x9C);
                    var conditionMask = restrictionType switch
                    {
                        1      => LogicalLinkConditions.DIVE_UNLOCKED,
                        3 or 4 => LogicalLinkConditions.LALAFELL_ONLY,
                        _      => LogicalLinkConditions.NONE
                    };
                    IntraZoneTeleports.Add(new(k, transform.Translation, destPos, conditionMask));
                    break;
                }
            }
        }
    }

    private unsafe void FillClientPaths
    (
        LayoutManager* layout,
        GameWorldState worldState
    )
    {
        var clientPathMap = layout->InstancesByType.FindPtr(InstanceType.ClientPath);
        if (clientPathMap        == null ||
            clientPathMap->Count == 0)
            return;

        var eventRangeMap = layout->InstancesByType.FindPtr(InstanceType.EventRange);
        var popRangeMap   = layout->InstancesByType.FindPtr(InstanceType.PopRange);

        if (eventRangeMap        == null ||
            eventRangeMap->Count == 0    ||
            popRangeMap          == null ||
            popRangeMap->Count   == 0)
            return;

        var pathSheet = worldState.GetLuminaSheet<EventMountGimmickPathMove>();
        if (pathSheet == null)
            return;

        var conditionSheet      = worldState.GetLuminaSheet<EventExtraConditionSet>();
        var eventRangePositions = CollectInstancePositions(layout, InstanceType.EventRange);
        var clientPathPositions = CollectInstancePositions(layout, InstanceType.ClientPath);
        var popRangePositions   = CollectInstancePositions(layout, InstanceType.PopRange);

        var wks       = WKSManager.Instance();
        var wksLoaded = wks != null && wks->IsLoaded;
        var devGrade = wksLoaded ?
                           wks->State.DevGrade :
                           (ushort)0;

        foreach (var row in pathSheet)
        {
            if (row.Unknown0 <= 0 ||
                row.Unknown1 <= 0 ||
                row.Unknown3 <= 0 ||
                row.Unknown5 != 0 ||
                row.Unknown7)
                continue;

            if (!eventRangePositions.TryGetValue((uint)row.Unknown0, out var eventRangePos) ||
                !clientPathPositions.TryGetValue((uint)row.Unknown1, out var clientPathPos) ||
                !popRangePositions.TryGetValue((uint)row.Unknown3, out var popPos))
                continue;

            if (row.Unknown4 != 0)
            {
                if (conditionSheet?.GetRowOrDefault(row.Unknown4) is not { } cond)
                    continue;

                var satisfied = cond.Unknown1 switch
                {
                    0 => true,
                    1 => wksLoaded && devGrade >= cond.Unknown0,
                    3 => wksLoaded && devGrade == cond.Unknown0,
                    _ => false
                };

                if (!satisfied)
                    continue;
            }

            var forward = clientPathPos - eventRangePos;
            forward.Y = 0f;

            Vector3 startPos;
            Vector3 triggerPos;

            if (forward.LengthSquared() > 1e-4f)
            {
                var dir = Vector3.Normalize(forward);
                startPos   = eventRangePos - (dir * CLIENT_PATH_APPROACH_OFFSET);
                triggerPos = eventRangePos + (dir * CLIENT_PATH_TRIGGER_OFFSET);
            }
            else
            {
                startPos   = eventRangePos;
                triggerPos = eventRangePos;
            }

            IntraZoneClientPaths.Add(new(row.RowId, startPos, popPos, triggerPos));
        }
    }

    private static unsafe Dictionary<uint, Vector3> CollectInstancePositions
    (
        LayoutManager* layout,
        InstanceType   instanceType
    )
    {
        var positions = new Dictionary<uint, Vector3>();
        var instances = layout->InstancesByType.FindPtr(instanceType);

        if (instances == null)
            return positions;

        foreach (var (_, entry) in *instances)
        {
            var inst = entry.Value;
            if (inst != null)
                positions[inst->Id.InstanceKey] = inst->GetTransformImpl()->Translation;
        }

        return positions;
    }

    private static unsafe HashSet<nint> CollectPassableInstances
    (
        LayoutManager* layout
    )
    {
        HashSet<nint> instances = [];
        var           groups    = layout->InstancesByType.FindPtr(InstanceType.SharedGroup);
        if (groups == null)
            return instances;

        foreach (var (_, entry) in *groups)
        {
            var group      = (SharedGroupLayoutInstance*)entry.Value;
            var controller = group->ActionController1;
            if (controller == null || controller->AnimationType is < 1 or > 3)
                continue;

            var door = (SGDoorActionController*)controller;

            foreach (var doorObject in door->DoorObjects)
            {
                if (doorObject.Value != null)
                    instances.Add((nint)doorObject.Value);
            }

            foreach (var collision in new ReadOnlySpan<nint>(&door->Collision, 4))
            {
                if (collision != 0)
                    instances.Add(collision);
            }
        }

        foreach (var (_, entry) in *groups)
        {
            var group = (SharedGroupLayoutInstance*)entry.Value;
            if (group->NestingLevel == 0)
                SceneTimelineGeometry.Collect(group, instances);
        }

        return instances;
    }

    #region 常量

    private const float CLIENT_PATH_APPROACH_OFFSET = 1.85f;
    private const float CLIENT_PATH_TRIGGER_OFFSET  = 0.5f;

    #endregion
}
