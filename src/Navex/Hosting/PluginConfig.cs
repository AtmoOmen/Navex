using Dalamud.Configuration;
using Lumina.Data;

namespace Navex.Hosting;

public sealed class PluginConfig : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    public Language UILanguage { get; set; } = Language.ChineseSimplified;

    public bool AutoLoadNavmesh { get; set; } = true;

    public int CacheRetentionDays { get; set; } = 7;

    public int CacheMaxSizeMegabytes { get; set; } = 1024;

    public bool RenderWhenGameUIHidden { get; set; }

    public bool ShowWaypoints { get; set; } = true;

    public bool ColorWaypointsByAction { get; set; } = true;

    public float WaypointLineThickness { get; set; } = 2.5f;

    public bool ShowWaypointNodes { get; set; } = true;

    public bool EnableDTR { get; set; } = true;

    public bool ShowDTRPrefix { get; set; }

    public DTRClickAction DTRIdleLeftClick { get; set; } = DTRClickAction.ToggleMainWindow;

    public DTRClickAction DTRIdleRightClick { get; set; } = DTRClickAction.None;

    public DTRClickAction DTRMovingLeftClick { get; set; } = DTRClickAction.TogglePause;

    public DTRClickAction DTRMovingRightClick { get; set; } = DTRClickAction.StopMovement;

    public bool CancelMoveOnUserInput { get; set; }

    public bool AutoMountOnManualMove { get; set; }

    public uint PreferredMountID { get; set; }

    public bool HandlePlayerStuck { get; set; } = true;

    public float UnstuckDetectionSeconds { get; set; } = 2.5f;

    public float PathTolerance { get; set; } = 0.05f;
}
