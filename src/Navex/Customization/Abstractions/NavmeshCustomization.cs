using Navex.Core.Build.Abstractions;
using Navex.Game.Scene;

namespace Navex.Customization.Abstractions;

public class NavmeshCustomization
{
    #region 覆写

    public virtual int Version => 0;

    // 野外、无人岛、云冠群岛
    public virtual bool IsFlyingSupported
    (
        SceneDefinition definition
    ) =>
        definition.TerritoryIntendedUse is 1 or 49 or 47;

    public virtual GroundBuildOptions CustomizeGroundOptions
    (
        SceneDefinition    definition,
        GroundBuildOptions options
    ) =>
        options;

    public virtual void CustomizeScene
    (
        SceneExtractor scene
    )
    {
    }

    public virtual void CustomizeOffMeshConnections
    (
        OffMeshConnectionBuilder builder
    )
    {
    }

    #endregion
}
