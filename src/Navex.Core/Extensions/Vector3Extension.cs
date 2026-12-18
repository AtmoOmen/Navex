using System.Numerics;
using DotRecast.Core.Numerics;

namespace Navex.Core.Extensions;

public static class Vector3Extension
{
    extension
    (
        Vector3 v
    )
    {
        public Vector3 Ceiling() =>
            new(MathF.Ceiling(v.X), MathF.Ceiling(v.Y), MathF.Ceiling(v.Z));

        public Vector3 Floor() =>
            new(MathF.Floor(v.X), MathF.Floor(v.Y), MathF.Floor(v.Z));

        public RcVec3f ToRecast() => new(v.X, v.Y, v.Z);

        public bool IsFinite() =>
            float.IsFinite(v.X) &&
            float.IsFinite(v.Y) &&
            float.IsFinite(v.Z);

        public bool TryNormalize
        (
            out Vector3 normalized,
            float       epsilon = 0.00001f
        )
        {
            if (v.LengthSquared() <= epsilon * epsilon)
            {
                normalized = default;
                return false;
            }

            normalized = Vector3.Normalize(v);
            return true;
        }

        public float HorizontalDistanceXZ
        (
            Vector3 other
        )
        {
            var dx = v.X                - other.X;
            var dz = v.Z                - other.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }
    }

    extension
    (
        Vector2 v
    )
    {
        public bool TryNormalize
        (
            out Vector2 normalized,
            float       epsilon = 0.00001f
        )
        {
            if (v.LengthSquared() <= epsilon * epsilon)
            {
                normalized = default;
                return false;
            }

            normalized = Vector2.Normalize(v);
            return true;
        }
    }

    extension
    (
        RcVec3f v
    )
    {
        public Vector3 ToSystem() => new(v.X, v.Y, v.Z);
    }
}
