using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;
using Navex.Core.World;

namespace Navex.Game.Scene.Links.Models;

public readonly record struct LayoutTriggerVolume
(
    InstanceType InstanceType,
    ulong        LayoutKey,
    Vector3      BoundsMin,
    Vector3      BoundsMax,
    Vector3      FallbackCenter
)
{
    public bool HasValidBounds =>
        BoundsMax.X > BoundsMin.X &&
        BoundsMax.Y > BoundsMin.Y &&
        BoundsMax.Z > BoundsMin.Z;

    public Vector3 Center =>
        HasValidBounds ?
            (BoundsMin + BoundsMax) * 0.5f :
            FallbackCenter;

    public static unsafe LayoutTriggerVolume FromInstance
    (
        InstanceType     instanceType,
        ulong            layoutKey,
        ILayoutInstance* instance,
        Vector3          fallbackCenter
    )
    {
        if (instance == null)
            return new(instanceType, layoutKey, Vector3.Zero, Vector3.Zero, fallbackCenter);

        var collider = ResolveCollider(instance);

        if (collider != null)
        {
            AABB bounds;
            collider->GetWorldBB(&bounds);

            if (IsValidBounds(bounds.Min, bounds.Max))
                return new(instanceType, layoutKey, bounds.Min, bounds.Max, fallbackCenter);
        }

        if (TryComputeTransformBounds(instance->GetTransformImpl(), out var transformMin, out var transformMax))
            return new(instanceType, layoutKey, transformMin, transformMax, fallbackCenter);

        return new(instanceType, layoutKey, Vector3.Zero, Vector3.Zero, fallbackCenter);
    }

    public unsafe bool IsInside
    (
        Vector3 position
    )
    {
        var collider = FindActiveCollider();

        if (collider != null)
            return collider->IsInside(&position);

        return HasValidBounds            &&
               position.X >= BoundsMin.X &&
               position.X <= BoundsMax.X &&
               position.Y >= BoundsMin.Y &&
               position.Y <= BoundsMax.Y &&
               position.Z >= BoundsMin.Z &&
               position.Z <= BoundsMax.Z;
    }

    public Vector3 ComputePlanningAnchor
    (
        bool groundOnly
    )
    {
        if (!HasValidBounds)
            return FallbackCenter;

        var center = Center;

        if (!groundOnly)
        {
            var aerialY = BoundsMin.Y + ((BoundsMax.Y - BoundsMin.Y) * AERIAL_ANCHOR_HEIGHT_RATIO);
            return center with
            {
                Y = aerialY
            };
        }

        var groundY = MathF.Min(BoundsMin.Y + WorldCharacterPhysics.COLLISION_SPHERE_RADIUS, center.Y);
        return center with
        {
            Y = groundY
        };
    }

    public Vector3 ComputeInteriorAimPoint
    (
        Vector3 fromPosition,
        bool    allowVertical
    )
    {
        if (!HasValidBounds)
            return FallbackCenter;

        var halfExtents = (BoundsMax - BoundsMin) * 0.5f;
        var insetX      = MathF.Min(INTERIOR_INSET, halfExtents.X * 0.5f);
        var insetY      = MathF.Min(INTERIOR_INSET, halfExtents.Y * 0.5f);
        var insetZ      = MathF.Min(INTERIOR_INSET, halfExtents.Z * 0.5f);

        var minX = BoundsMin.X + insetX;
        var maxX = BoundsMax.X - insetX;
        var minY = BoundsMin.Y + insetY;
        var maxY = BoundsMax.Y - insetY;
        var minZ = BoundsMin.Z + insetZ;
        var maxZ = BoundsMax.Z - insetZ;

        var aim = new Vector3
        (
            Math.Clamp(fromPosition.X, minX, maxX),
            Math.Clamp(fromPosition.Y, minY, maxY),
            Math.Clamp(fromPosition.Z, minZ, maxZ)
        );

        var dx = aim.X - fromPosition.X;
        var dz = aim.Z - fromPosition.Z;
        var dy = allowVertical ?
                     aim.Y - fromPosition.Y :
                     0f;

        return (dx * dx) + (dy * dy) + (dz * dz) <= INTERIOR_EPSILON_SQ ?
                   Center :
                   aim;
    }

    private unsafe Collider* FindActiveCollider()
    {
        var layoutWorld = LayoutWorld.Instance();

        if (layoutWorld == null)
            return null;

        var instance = FindInstanceInLayout(layoutWorld->ActiveLayout);

        if (instance != null)
            return ResolveCollider(instance);

        var globalInstance = FindInstanceInLayout(layoutWorld->GlobalLayout);
        return globalInstance != null ?
                   ResolveCollider(globalInstance) :
                   null;
    }

    private unsafe ILayoutInstance* FindInstanceInLayout
    (
        LayoutManager* layout
    )
    {
        if (layout            == null ||
            layout->InitState != 7)
            return null;

        var map = layout->InstancesByType.FindPtr(InstanceType);
        return map != null ?
                   map->FindPtr(LayoutKey) :
                   null;
    }

    private static unsafe Collider* ResolveCollider
    (
        ILayoutInstance* instance
    )
    {
        var collider = instance->GetCollider2();
        return collider != null ?
                   collider :
                   instance->GetCollider();
    }

    private static unsafe bool TryComputeTransformBounds
    (
        Transform*  transform,
        out Vector3 min,
        out Vector3 max
    )
    {
        min = Vector3.Zero;
        max = Vector3.Zero;

        if (transform == null)
            return false;

        var translation = transform->Translation;
        var scale       = transform->Scale;

        if (!IsFinite(translation) ||
            !IsFinite(scale))
            return false;

        var sx = MathF.Abs(scale.X);
        var sy = MathF.Abs(scale.Y);
        var sz = MathF.Abs(scale.Z);

        if (sx <= MIN_TRANSFORM_SCALE ||
            sy <= MIN_TRANSFORM_SCALE ||
            sz <= MIN_TRANSFORM_SCALE)
            return false;

        var rot = Matrix4x4.CreateFromQuaternion(transform->Rotation);
        var ext = new Vector3
        (
            (MathF.Abs(rot.M11) * sx) + (MathF.Abs(rot.M21) * sy) + (MathF.Abs(rot.M31) * sz),
            (MathF.Abs(rot.M12) * sx) + (MathF.Abs(rot.M22) * sy) + (MathF.Abs(rot.M32) * sz),
            (MathF.Abs(rot.M13) * sx) + (MathF.Abs(rot.M23) * sy) + (MathF.Abs(rot.M33) * sz)
        );

        min = translation - ext;
        max = translation + ext;
        return IsValidBounds(min, max);
    }

    private static bool IsValidBounds
    (
        Vector3 min,
        Vector3 max
    ) =>
        IsFinite(min) &&
        IsFinite(max) &&
        max.X > min.X &&
        max.Y > min.Y &&
        max.Z > min.Z;

    private static bool IsFinite
    (
        Vector3 value
    ) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);

    #region 常量

    private const float AERIAL_ANCHOR_HEIGHT_RATIO = 0.65f;

    private const float MIN_TRANSFORM_SCALE = 0.05f;

    private const float INTERIOR_INSET = 0.35f;

    private const float INTERIOR_EPSILON_SQ = 1e-4f;

    #endregion
}
