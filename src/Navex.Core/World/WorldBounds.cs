using System.Numerics;

namespace Navex.Core.World;

public static class WorldBounds
{
    public const float MIN = -1024f;

    public const float MAX = 1024f;

    public const float EXTENT = MAX - MIN;

    public static readonly Vector3 MinVector = new(MIN);

    public static readonly Vector3 MaxVector = new(MAX);

    public static readonly Vector3 SizeVector = new(EXTENT);

    public static bool Contains
    (
        Vector3 point
    ) =>
        point is { X: >= MIN and <= MAX, Y: >= MIN and <= MAX, Z: >= MIN and <= MAX };
}
