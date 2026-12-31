using System.Globalization;
using Navex.Core.Data;

namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public int SceneVersion { get; init; }

    public int CustomizationVersion { get; init; }

    public ContentHash? SceneHash { get; init; }

    public static string ComputeBuildSignature() =>
        string.Create
        (
            CultureInfo.InvariantCulture,
            $"v={BUILD_VERSION};r={CAPSULE_RADIUS:F2};gc={GROUND_CLEARANCE:F2};hc={HEAD_CLEARANCE:F2};"
        );

    #region 常量

    // 飞行体素化、高层图算法或飞行物理参数变更时递增；会使全部飞行缓存失效重建
    // 如果不是确定会影响90%以上的地图，不要随便提升版本，一提升就会触发所有区域的全量构建。
    public const int BUILD_VERSION = 6;

    public const float CAPSULE_RADIUS = 0.60f;

    public const float GROUND_CLEARANCE = 0.80f;

    public const float HEAD_CLEARANCE = 1.55f;

    public const float CAPSULE_BOTTOM_CENTER_Y = -GROUND_CLEARANCE + CAPSULE_RADIUS;

    public const float CAPSULE_TOP_CENTER_Y = HEAD_CLEARANCE - CAPSULE_RADIUS;

    public const float CAPSULE_MID_CENTER_Y = (CAPSULE_BOTTOM_CENTER_Y + CAPSULE_TOP_CENTER_Y) * 0.5f;

    public const float CAPSULE_HALF_SEGMENT_Y = (CAPSULE_TOP_CENTER_Y - CAPSULE_BOTTOM_CENTER_Y) * 0.5f;

    #endregion
}
