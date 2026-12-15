using System.Numerics;
using Point = SharpDX.Vector3;

namespace Navex.UI.Rendering;

public static class RenderVectorExtensions
{
    public static Point AsPoint
    (
        this Vector3 value
    ) =>
        new(value.X, value.Y, value.Z);
}
