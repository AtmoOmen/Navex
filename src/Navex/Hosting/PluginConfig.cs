using Dalamud.Configuration;
using Lumina.Data;

namespace Navex.Hosting;

public sealed class PluginConfig : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public Language UILanguage { get; set; } = Language.ChineseSimplified;

    public bool AutoLoadNavmesh { get; set; } = true;

    public int CacheRetentionDays { get; set; } = 7;

    public bool EnableDTR { get; set; } = true;

    public bool AlignCameraToMovement { get; set; }

    public float AlignCameraHeight { get; set; } = -15f;

    public bool ShowWaypoints { get; set; } = true;

    public bool RenderWhenGameUIHidden { get; set; }

    public bool CancelMoveOnUserInput { get; set; }

    public bool HandlePlayerStuck { get; set; } = true;

    public float UnstuckDetectionSeconds { get; set; } = 2f;

    public float UnstuckCooldownSeconds { get; set; } = 3f;

    public float PathTolerance { get; set; } = 0.05f;
}
