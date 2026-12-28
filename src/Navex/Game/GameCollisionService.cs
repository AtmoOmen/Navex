using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Navex.Core.Build.Enums;
using Navex.Core.World;
using CSFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Navex.Game;

public static partial class GameCollisionService
{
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

    public static unsafe bool TrySampleGroundHeight
    (
        Vector3   referencePoint,
        out float groundY
    )
    {
        groundY = 0f;

        var framework = CSFramework.Instance();

        if (framework == null)
            return false;

        var module = framework->BGCollisionModule;

        if (module               == null ||
            module->SceneManager == null)
            return false;

        var origin = new Vector4
        (
            referencePoint.X,
            referencePoint.Y + WorldCharacterPhysics.MAX_CLIMB_HEIGHT,
            referencePoint.Z,
            RAYCAST_EPSILON
        );
        var direction   = -Vector3.UnitY;
        var maxDistance = WorldCharacterPhysics.MAX_CLIMB_HEIGHT * 2f;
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

                if (!hasHit ||
                    candidateHit.Distance < bestHit.Distance)
                {
                    bestHit = candidateHit;
                    hasHit  = true;
                }
            }
        }
        finally
        {
            ReleaseSRWLockShared(lockPtr);
        }

        if (!hasHit)
            return false;

        if (bestHit.Normal.LengthSquared() > VECTOR_EPSILON_SQ &&
            bestHit.Normal.Y               < WalkableNormalY)
            return false;

        groundY = bestHit.Point.Y;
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
