using System.Numerics;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Build.Ground.Models;
using Navex.Core.Build.Models;

namespace Navex.Customization;

public sealed class OffMeshConnectionBuilder
{
    private readonly List<OffMeshConnection> connections = [];

    public IReadOnlyList<OffMeshConnection> Connections => connections;

    public void AddOffMeshConnection
    (
        Vector3                      ptA,
        Vector3                      ptB,
        float                        radius           = 0.5f,
        bool                         bidirectional    = false,
        int                          userID           = 0,
        NavmeshLinkTraversalProfile? traversalProfile = null
    ) =>
        AddOffMeshConnection
        (
            ptA,
            ptB,
            radius,
            bidirectional,
            userID,
            NavmeshArea.ManualOffMesh,
            NavmeshPolyFlags.ManualOffMesh,
            NavmeshOffMeshKind.ManualOffMesh,
            traversalProfile
        );

    public void AddShortcutConnection
    (
        Vector3                      ptA,
        Vector3                      ptB,
        float                        radius           = 0.5f,
        bool                         bidirectional    = false,
        int                          userID           = 0,
        NavmeshLinkTraversalProfile? traversalProfile = null
    ) =>
        AddOffMeshConnection
        (
            ptA,
            ptB,
            radius,
            bidirectional,
            userID,
            NavmeshArea.Shortcut,
            NavmeshPolyFlags.Shortcut,
            NavmeshOffMeshKind.Shortcut,
            traversalProfile
        );

    public void AddTeleportConnection
    (
        Vector3                      ptA,
        Vector3                      ptB,
        float                        radius           = 0.5f,
        bool                         bidirectional    = false,
        int                          userID           = 0,
        NavmeshLinkTraversalProfile? traversalProfile = null
    ) =>
        AddOffMeshConnection
        (
            ptA,
            ptB,
            radius,
            bidirectional,
            userID,
            NavmeshArea.Teleport,
            NavmeshPolyFlags.Teleport,
            NavmeshOffMeshKind.Teleport,
            traversalProfile
        );

    public void AddClientPathConnection
    (
        Vector3                      ptA,
        Vector3                      ptB,
        float                        radius           = 0.5f,
        bool                         bidirectional    = false,
        int                          userID           = 0,
        NavmeshLinkTraversalProfile? traversalProfile = null
    ) =>
        AddOffMeshConnection
        (
            ptA,
            ptB,
            radius,
            bidirectional,
            userID,
            NavmeshArea.ClientPath,
            NavmeshPolyFlags.ClientPath,
            NavmeshOffMeshKind.ClientPath,
            traversalProfile
        );

    public void AddOffMeshConnection
    (
        Vector3                      ptA,
        Vector3                      ptB,
        float                        radius,
        bool                         bidirectional,
        int                          userID,
        NavmeshArea                  area,
        NavmeshPolyFlags             flags,
        NavmeshOffMeshKind           kind,
        NavmeshLinkTraversalProfile? traversalProfile = null
    ) =>
        connections.Add
        (
            new
            (
                ptA,
                ptB,
                radius,
                bidirectional,
                userID,
                (int)area,
                (int)flags,
                (int)kind,
                traversalProfile
            )
        );

    public List<OffMeshConnection> Build() => [.. connections];
}
