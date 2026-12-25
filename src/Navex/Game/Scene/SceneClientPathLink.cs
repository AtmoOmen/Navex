using System.Numerics;

namespace Navex.Game.Scene;

public readonly record struct SceneClientPathLink
(
    uint    RowID,
    Vector3 Start,
    Vector3 End,
    Vector3 TriggerPoint
);
