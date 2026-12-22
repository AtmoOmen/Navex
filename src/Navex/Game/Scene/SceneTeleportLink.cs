using System.Numerics;

namespace Navex.Game.Scene;

public readonly record struct SceneTeleportLink
(
    ulong   Key,
    Vector3 Start,
    Vector3 End,
    uint    ConditionMask
);
