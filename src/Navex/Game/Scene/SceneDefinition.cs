using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Lumina.Excel.Sheets;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Models;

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
    public List<SceneLinkDescriptor> AutoLinks = [];

    public unsafe void FillFromActiveLayout
    (
        GameLayoutService                 layoutService,
        GameWorldState                    worldState,
        IReadOnlyList<ISceneLinkProvider> linkProviders
    )
    {
        FillFromLayout(LayoutWorld.Instance()->GlobalLayout, layoutService, worldState, linkProviders);
        FillFromLayout(LayoutWorld.Instance()->ActiveLayout, layoutService, worldState, linkProviders);
    }

    public unsafe void FillMetadataFromActiveLayout
    (
        GameLayoutService                 layoutService,
        GameWorldState                    worldState,
        IReadOnlyList<ISceneLinkProvider> linkProviders
    )
    {
        FillMetadataFromLayout(LayoutWorld.Instance()->GlobalLayout, layoutService, worldState, linkProviders);
        FillMetadataFromLayout(LayoutWorld.Instance()->ActiveLayout, layoutService, worldState, linkProviders);
    }

    public unsafe void FillMetadataFromLayout
    (
        LayoutManager*                    layout,
        GameLayoutService                 layoutService,
        GameWorldState                    worldState,
        IReadOnlyList<ISceneLinkProvider> linkProviders
    )
    {
        if (layout            == null ||
            layout->InitState != 7    ||
            layout->FestivalStatus is > 0 and < 5)
            return;

        FillCommonMetadata(layout, layoutService, worldState);
        CollectAutoLinks(layout, worldState, linkProviders);
    }

    public unsafe void FillFromLayout
    (
        LayoutManager*                    layout,
        GameLayoutService                 layoutService,
        GameWorldState                    worldState,
        IReadOnlyList<ISceneLinkProvider> linkProviders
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

        FillExitRanges(layout);
        CollectAutoLinks(layout, worldState, linkProviders);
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

    private unsafe void FillExitRanges
    (
        LayoutManager* layout
    )
    {
        var exitRanges = layout->InstancesByType.FindPtr(InstanceType.ExitRange);

        if (exitRanges == null)
            return;

        foreach (var (k, v) in *exitRanges)
        {
            var cast = (ExitRangeLayoutInstance*)v.Value;

            if (cast->ExitType == ExitRangeType.ZoneLine)
                ExitRanges.Add((k, *v.Value->GetTransformImpl()));
        }
    }

    private unsafe void CollectAutoLinks
    (
        LayoutManager*                    layout,
        GameWorldState                    worldState,
        IReadOnlyList<ISceneLinkProvider> linkProviders
    )
    {
        if (linkProviders.Count == 0)
            return;

        var collectContext = new SceneLinkCollectContext(layout, worldState);

        foreach (var provider in linkProviders)
            provider.Collect(collectContext, AutoLinks);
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

            if (controller == null)
                continue;

            var door = (SGDoorActionController*)controller;

            switch (controller->AnimationType)
            {
                case 1 when door->Range != null:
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

                    break;

                case 2:
                    foreach (var collision in new ReadOnlySpan<nint>(&door->Collision, 4))
                    {
                        if (collision != 0)
                            instances.Add(collision);
                    }

                    break;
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

    // 场景碰撞提取或过滤规则变更时递增；不参与地面瓦片哈希，仅触发几何变化瓦片及受影响地图飞行缓存的增量重建
    public const int SCENE_VERSION = 1;

    #endregion
}
