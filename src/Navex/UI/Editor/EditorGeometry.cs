using System.Numerics;
using Point = SharpDX.Vector3;

namespace Navex.UI.Editor;

internal static class EditorGeometry
{
    public static Point AsPoint(this Vector3 value) => new(value.X, value.Y, value.Z);
}
