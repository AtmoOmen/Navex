using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Navex.Core.Build.Enums;
using Navex.Core.World;
using CSFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Navex.Game;

public static partial class GameCollisionService
{
    public readonly record struct CollisionHit
    (
        Vector3 Point,
        Vector3 Normal,
        float   Distance
    );

    public static unsafe bool IsWithinSafeStreamingRadius
    (
        Vector3 point
    )
    {
        var framework = CSFramework.Instance();

        if (framework == null)
            return false;

        var module = framework->BGCollisionModule;

        if (module                        == null ||
            module->SceneManager          == null ||
            module->LoadInProgressCounter > 0)
            return false;

        var sphere     = module->SceneManager->StreamingSphere;
        var safeRadius = sphere.W - WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;

        if (safeRadius <= 0f)
            return false;

        var dx = point.X - sphere.X;
        var dy = point.Y - sphere.Y;
        var dz = point.Z - sphere.Z;
        return (dx * dx) + (dy * dy) + (dz * dz) <= safeRadius * safeRadius;
    }

    public static Vector3 ProjectToGround
    (
        Vector3 point
    )
    {
        if (IsWithinSafeStreamingRadius(point) &&
            TrySampleGroundHeight(point, out var groundY))
        {
            return point with
            {
                Y = groundY
            };
        }

        return point;
    }

    public static bool TrySampleGroundHeight
    (
        Vector3   referencePoint,
        out float groundY
    )
    {
        groundY = 0f;

        var origin = referencePoint with
        {
            Y = referencePoint.Y + WorldCharacterPhysics.MAX_CLIMB_HEIGHT
        };

        if (!TryRaycast(origin, -Vector3.UnitY, WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 2f, out var hit))
            return false;

        if (hit.Normal.LengthSquared() > VECTOR_EPSILON_SQ &&
            hit.Normal.Y               < WalkableNormalY)
            return false;

        groundY = hit.Point.Y;
        return true;
    }

    public static bool TryRaycastObstacle
    (
        Vector3          origin,
        Vector3          direction,
        float            maxDistance,
        out CollisionHit hit
    )
    {
        hit = default;

        var lenSq = direction.LengthSquared();

        if (lenSq       <= VECTOR_EPSILON_SQ ||
            maxDistance <= 0f)
            return false;

        var normalizedDir = direction / MathF.Sqrt(lenSq);
        return TryRaycast(origin, normalizedDir, maxDistance, out hit);
    }

    private static unsafe bool TryRaycast
    (
        Vector3          originPoint,
        Vector3          unitDirection,
        float            maxDistance,
        out CollisionHit hit
    )
    {
        hit = default;

        var framework = CSFramework.Instance();

        if (framework == null)
            return false;

        var module = framework->BGCollisionModule;

        if (module               == null ||
            module->SceneManager == null)
            return false;

        var origin = new Vector4
        (
            originPoint.X,
            originPoint.Y,
            originPoint.Z,
            RAYCAST_EPSILON
        );
        var direction = unitDirection;
        var filter = new RaycastMaterialFilter
        {
            Mask  = CHARACTER_GROUND_MATERIAL_MASK,
            Value = CHARACTER_GROUND_MATERIAL_VALUE
        };
        var parameters = new RaycastParams
        {
            Algorithm      = RAYCAST_MATERIAL_ALGORITHM,
            Origin         = &origin,
            Direction      = &direction,
            MaxDistance    = &maxDistance,
            MaterialFilter = &filter
        };

        var lockPtr = &module->UpdateTaskLock;
        var hasHit  = false;
        var bestHit = default(RaycastHit);

        AcquireSRWLockShared(lockPtr);

        try
        {
            foreach (var scene in module->SceneManager->Scenes)
            {
                if (scene == null)
                    continue;

                var candidateHit = default(RaycastHit);

                if (!scene->Raycast(&candidateHit, MOVEMENT_LAYER_MASK, &parameters))
                    continue;

                if (hasHit &&
                    candidateHit.Distance >= bestHit.Distance)
                    continue;

                bestHit = candidateHit;
                hasHit  = true;
            }
        }
        finally
        {
            ReleaseSRWLockShared(lockPtr);
        }

        if (!hasHit)
            return false;

        hit = new(bestHit.Point, bestHit.Normal, bestHit.Distance);
        return true;
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial void AcquireSRWLockShared
    (
        nint* srwLock
    );

    [LibraryImport("kernel32.dll")]
    private static unsafe partial void ReleaseSRWLockShared
    (
        nint* srwLock
    );

    #region 常量

    private const int RAYCAST_MATERIAL_ALGORITHM = 4;

    private const ulong MOVEMENT_LAYER_MASK = 1UL;

    private const ulong CHARACTER_GROUND_MATERIAL_MASK = (ulong)(CollisionMaterialFlags.CharacterCollision | CollisionMaterialFlags.WaterSurface);

    private const ulong CHARACTER_GROUND_MATERIAL_VALUE = (ulong)CollisionMaterialFlags.CharacterCollision;

    private const float RAYCAST_EPSILON = 1e-3f;

    private const float VECTOR_EPSILON_SQ = 1e-4f;

    private static readonly float WalkableNormalY = MathF.Cos(WorldCharacterPhysics.MAX_WALKABLE_SLOPE_DEG * (MathF.PI / 180f));

    #endregion
}
