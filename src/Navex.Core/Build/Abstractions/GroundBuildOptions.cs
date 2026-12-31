namespace Navex.Core.Build.Abstractions;

public sealed record GroundBuildOptions
{
    public bool GenerateUpwardJumpLinks { get; init; } = true;

    public bool GenerateDropDownLinks { get; init; } = true;

    public int SceneVersion { get; init; }

    public int CustomizationVersion { get; init; }

    public string ComputeBuildSignature()
    {
        var up = GenerateUpwardJumpLinks ?
                     '1' :
                     '0';
        var drop = GenerateDropDownLinks ?
                       '1' :
                       '0';
        return $"v={BUILD_VERSION};up={up};drop={drop};";
    }

    #region 常量

    // 地面构建算法或物理参数变更时递增；参与瓦片哈希，会使全部地面瓦片缓存失效重建
    // 如果不是确定会影响90%以上的地图，不要随便提升版本，一提升就会触发所有区域的全量构建。
    public const int BUILD_VERSION = 11;

    #endregion
}
