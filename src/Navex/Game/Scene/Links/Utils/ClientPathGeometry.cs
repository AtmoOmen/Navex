using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;

namespace Navex.Game.Scene.Links.Utils;

internal static unsafe class ClientPathGeometry
{
    public static bool TryGetEndpoints
    (
        PathLayoutInstance* path,
        out Vector3         start,
        out Vector3         end
    )
    {
        if (path                      == null ||
            path->Data                == null ||
            path->Data->ControlPoints == null ||
            path->Data->Count         < 2)
        {
            start = default;
            end   = default;
            return false;
        }

        var points    = path->Data->ControlPoints;
        var lastIndex = path->Data->Count - 1;

        start = points[0].Position;
        end   = points[lastIndex].Position;
        return true;
    }
}
