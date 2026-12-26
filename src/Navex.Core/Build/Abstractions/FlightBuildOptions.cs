using System.Globalization;
using Navex.Core.Data;
using Navex.Core.World;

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
            $"v={BUILD_VERSION};r={WorldCharacterPhysics.FLIGHT_CAPSULE_RADIUS:F2};gc={WorldCharacterPhysics.FLIGHT_GROUND_CLEARANCE:F2};hc={WorldCharacterPhysics.FLIGHT_HEAD_CLEARANCE:F2};"
        );

    #region 常量

    // 飞行体素化、高层图算法或飞行物理参数变更时递增；会使全部飞行缓存失效重建
    public const int BUILD_VERSION = 6;

    #endregion
}
