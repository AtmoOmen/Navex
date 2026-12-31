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

    public static bool TryGetInitialDirection
    (
        PathLayoutInstance* path,
        out Vector3         direction
    )
    {
        if (path                      == null ||
            path->Data                == null ||
            path->Data->ControlPoints == null ||
            path->Data->Count         < 2)
        {
            direction = default;
            return false;
        }

        var points  = path->Data->ControlPoints;
        var forward = points[1].Position - points[0].Position;
        forward.Y = 0f;

        if (forward.LengthSquared() <= 1e-4f)
        {
            direction = default;
            return false;
        }

        direction = Vector3.Normalize(forward);
        return true;
    }
}
