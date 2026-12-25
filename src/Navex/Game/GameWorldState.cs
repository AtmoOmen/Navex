using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Data;
using Lumina.Excel;
using CSFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Navex.Game;

public sealed class GameWorldState
(
    IDataManager   dataManager,
    ICondition     condition,
    IObjectTable   objectTable,
    ITargetManager targetManager,
    IClientState   clientState
)
{
    public unsafe Language ClientLanguage =>
        (Language)(CSFramework.Instance()->ClientLanguage + 1);

    public bool IsInCutscene =>
        condition.Any(ConditionFlag.WatchingCutscene, ConditionFlag.OccupiedInCutSceneEvent);

    public unsafe bool IsTerritoryFullyLoaded =>
        GameMain.Instance()->TerritoryLoadState == 2;

    public uint CurrentTerritoryID => clientState.TerritoryType;

    public IPlayerCharacter? LocalPlayer => objectTable.LocalPlayer;

    public IGameObject? Target => targetManager.Target;

    public IGameObject? FocusTarget => targetManager.FocusTarget;

    public unsafe Vector3 ReferencePosition
    {
        get
        {
            var sphere = CSFramework.Instance()->BGCollisionModule->ForcedStreamingSphere;
            return new(sphere.X, sphere.Y, sphere.Z);
        }
    }

    public T? GetLuminaRow<T>
    (
        uint rowID
    ) where T : struct, IExcelRow<T> =>
        dataManager.GameData.GetExcelSheet<T>()?.GetRowOrDefault(rowID);

    public ExcelSheet<T>? GetLuminaSheet<T>() where T : struct, IExcelRow<T> =>
        dataManager.GameData.GetExcelSheet<T>();

    public unsafe bool TryGetFlagMarker
    (
        out FlagMarker marker
    )
    {
        marker = default;

        var map = AgentMap.Instance();

        if (map                  == null ||
            map->FlagMarkerCount == 0)
            return false;

        var raw = map->FlagMapMarkers[0];
        marker = new(raw.TerritoryId, raw.MapId, new(raw.XFloat, raw.YFloat));
        return true;
    }

    public static bool TrySampleGroundHeight
    (
        Vector3   referencePoint,
        out float groundY
    )
    {
        groundY = 0f;

        var origin = new Vector3(referencePoint.X, referencePoint.Y + 0.5f, referencePoint.Z);

        if (!BGCollisionModule.RaycastMaterialFilter(origin, -Vector3.UnitY, out var hit, 1.5f))
            return false;

        groundY = hit.Point.Y;
        return true;
    }
}
