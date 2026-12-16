using System.Numerics;

namespace Navex.Game;

public readonly record struct FlagMarker
(
    uint    TerritoryID,
    uint    MapID,
    Vector2 Position
);
