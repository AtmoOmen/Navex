using Navex.Core.Build.Enums;
using Navex.Core.Geometry;

namespace Navex.Core.Build.Models;

public sealed class MeshInstance
(
    ulong          id,
    Matrix4x3      worldTransform,
    AABB           worldBounds,
    ulong          material,
    PrimitiveFlags forceSetPrimFlags,
    PrimitiveFlags forceClearPrimFlags,
    ulong          materialMask = 0
)
{
    public ulong          ID                  = id;
    public ulong          Material            = material;
    public ulong          MaterialMask        = materialMask;
    public Matrix4x3      WorldTransform      = worldTransform;
    public AABB           WorldBounds         = worldBounds;
    public PrimitiveFlags ForceSetPrimFlags   = forceSetPrimFlags;
    public PrimitiveFlags ForceClearPrimFlags = forceClearPrimFlags;

    public ulong GetEffectiveMaterial
    (
        Primitive primitive
    ) =>
        MaterialMask != 0 ?
            (primitive.Material & ~MaterialMask) | (Material & MaterialMask) :
            primitive.Material;

    public PrimitiveFlags GetPrimitiveFlags
    (
        Primitive primitive
    )
    {
        var flags = primitive.Flags;

        if (MaterialMask != 0)
        {
            var originalFlags     = CollisionMaterial.GetFlags(primitive.Material);
            var effectiveMaterial = GetEffectiveMaterial(primitive);
            flags = (flags & ~originalFlags) | CollisionMaterial.GetFlags(effectiveMaterial);
        }

        return (flags & ~ForceClearPrimFlags) | ForceSetPrimFlags;
    }
}
