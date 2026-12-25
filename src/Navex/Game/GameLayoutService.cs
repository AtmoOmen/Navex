using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Lumina.Excel.Sheets;
using Navex.Game.Scene;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game;

public sealed unsafe class GameLayoutService
(
    ISigScanner                     sigScanner,
    GameWorldState                  worldState,
    IEnumerable<ISceneLinkProvider> linkProviders
)
{
    private readonly IReadOnlyList<ISceneLinkProvider> linkProviders = [.. linkProviders];

    private delegate uint GetEnabledRequirementIndexDelegate
    (
        ExdZoneSharedGroup* instance
    );

    private readonly GetEnabledRequirementIndexDelegate getEnabledRequirementIndex = Marshal.GetDelegateForFunctionPointer<GetEnabledRequirementIndexDelegate>
        (sigScanner.ScanText("E8 ?? ?? ?? ?? 0F B6 53 6C"));

    public uint[] GetZoneSharedGroupsEnabled
    (
        uint territoryType
    )
    {
        var territory = worldState.GetLuminaRow<TerritoryType>(territoryType);
        if (territory == null)
            return [];

        var rows    = territory.Value.ZoneSharedGroup.Value.ToList();
        var indices = new uint[rows.Count];

        for (var i = 0; i < rows.Count; i++)
        {
            ExdZoneSharedGroup exd = rows[i];
            indices[i] = getEnabledRequirementIndex(&exd);
        }

        return indices;
    }

    public string GetCurrentLayoutKey()
    {
        var layout = LayoutWorld.Instance()->ActiveLayout;
        if (layout            == null ||
            layout->InitState != 7    ||
            layout->FestivalStatus is > 0 and < 5)
            return string.Empty;

        var filter = FindFilter(layout);
        var filterKey = filter != null ?
                            filter->Key :
                            0;
        var territoryID = filter != null ?
                              filter->TerritoryTypeId :
                              layout->TerritoryTypeId;
        var territory = worldState.GetLuminaRow<TerritoryType>(territoryID);

        if (territory?.TerritoryIntendedUse.RowId == 60)
        {
            var festival = layout->ActiveFestivals[0];
            if (festival is { Id: 0, Phase: 0 })
                return string.Empty;
        }

        var sharedGroups = GetZoneSharedGroupsEnabled(territoryID);
        return $"{territory?.Bg}//{filterKey:X}//{FormatFestivals(layout->ActiveFestivals)}//{string.Join('.', sharedGroups)}";
    }

    public string GetShardKey
    (
        SceneDefinition scene
    )
    {
        var territory = worldState.GetLuminaRow<TerritoryType>(scene.TerritoryID);
        var bg        = territory?.Bg.ToString();
        return string.IsNullOrWhiteSpace(bg) ?
                   $"territory_{scene.TerritoryID}" :
                   bg.Replace('/', '_');
    }

    public string GetCacheKey
    (
        SceneDefinition scene
    )
    {
        var layout = LayoutWorld.Instance()->ActiveLayout;
        var filter = FindFilter(layout);
        var filterKey = filter != null ?
                            filter->Key :
                            0;
        return $"{GetShardKey(scene)}__{filterKey:X}__{FormatHexNumbers(scene.FestivalLayers)}__{FormatHexNumbers(scene.ZoneSGs)}";
    }

    public SceneDefinition CaptureActiveScene()
    {
        var scene = new SceneDefinition();
        scene.FillFromActiveLayout(this, worldState, linkProviders);
        return scene;
    }

    public SceneDefinition CaptureActiveSceneMetadata()
    {
        var scene = new SceneDefinition();
        scene.FillMetadataFromActiveLayout(this, worldState, linkProviders);
        return scene;
    }

    public static string ReadString
    (
        byte* data
    ) =>
        data != null ?
            MemoryHelper.ReadStringNullTerminated((nint)data) :
            string.Empty;

    public static string ReadString
    (
        RefCountedString* data
    ) =>
        data != null ?
            data->DataString :
            string.Empty;

    public static ILayoutInstance* FindInstance
    (
        LayoutManager* layout,
        ulong          key
    )
    {
        foreach (var (_, instances) in layout->InstancesByType)
        {
            var found = instances.Value->FindPtr(key);
            if (found != null)
                return found;
        }

        return null;
    }

    public static LayoutManager.Filter* FindFilter
    (
        LayoutManager* layout
    )
    {
        if (layout->CfcId != 0)
        {
            foreach (var (_, value) in layout->Filters)
            {
                if (value.Value->CfcId == layout->CfcId)
                    return value.Value;
            }
        }

        if (layout->TerritoryTypeId != 0)
        {
            foreach (var (_, value) in layout->Filters)
            {
                if (value.Value->TerritoryTypeId == layout->TerritoryTypeId)
                    return value.Value;
            }
        }

        return layout->TerritoryTypeId == 0 ?
                   layout->Filters.FindPtr(layout->LayerFilterKey) :
                   null;
    }

    public static bool IsLayerActiveForFestival
    (
        FileLayerGroupLayer*    layer,
        Span<GameMain.Festival> festivals
    )
    {
        if (layer->Festival.Id == 0)
            return true;

        if (layer->Festival.Phase != 0)
        {
            foreach (var festival in festivals)
            {
                if (festival.Id    == layer->Festival.Id &&
                    festival.Phase == layer->Festival.Phase)
                    return true;
            }

            return false;
        }

        foreach (var festival in festivals)
        {
            if (festival.Id == layer->Festival.Id)
                return true;
        }

        return false;
    }

    public static bool IsLayerActiveForFilter
    (
        FileLayerGroupLayer* layer,
        uint                 filterID
    )
    {
        var filter = layer->Filter;
        return filter == null ||
               filter->Operation switch
               {
                   FileLayerGroupLayerFilter.Op.Match   => filter->Entries.Contains(filterID),
                   FileLayerGroupLayerFilter.Op.NoMatch => !filter->Entries.Contains(filterID),
                   _                                    => true
               };
    }

    public static string FormatFestival
    (
        GameMain.Festival festival
    ) =>
        $"{(uint)(festival.Phase << 16) | festival.Id:X}";

    public static string FormatFestivals
    (
        ReadOnlySpan<GameMain.Festival> festivals
    ) =>
        $"{FormatFestival(festivals[0])}.{FormatFestival(festivals[1])}.{FormatFestival(festivals[2])}.{FormatFestival(festivals[3])}";

    private static string FormatHexNumbers<T>
    (
        IEnumerable<T> numbers
    ) where T : INumber<T> =>
        string.Join('.', numbers.Select(n => n.ToString("X", CultureInfo.InvariantCulture)));
}
