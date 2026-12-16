namespace Navex.Core.World;

public static class WorldCharacterPhysics
{
    public const float MOVE_SPEED = 6f;

    public const float GRAVITY = 30f;

    public const float JUMP_SPEED = 10.4f;

    public const float JUMP_HEIGHT = JUMP_SPEED * JUMP_SPEED / (2f * GRAVITY);

    public const float TERMINAL_FALL_SPEED = 25f;

    public const float COLLISION_SPHERE_RADIUS = 0.5f;

    public const float COLLISION_SPHERE_CENTER_Y = 1.01f;

    public const float CHARACTER_HEIGHT = COLLISION_SPHERE_CENTER_Y + COLLISION_SPHERE_RADIUS;

    public const float MAX_CLIMB_HEIGHT = 0.51f;

    public const float MAX_SAFE_JUMP_HEIGHT = 1.50f;

    public const float MAX_WALKABLE_SLOPE_DEG = 55.1f;

    public static float EvaluateJumpHeight
    (
        float elapsedTime
    ) =>
        (JUMP_SPEED * elapsedTime) - (0.5f * GRAVITY * elapsedTime * elapsedTime);

    public static bool TryComputeJumpClearanceTimeWindow
    (
        float     deltaY,
        out float minTime,
        out float maxTime
    )
    {
        minTime = 0f;
        maxTime = 0f;

        if (deltaY <= 0f)
        {
            return false;
        }

        var discriminant = (JUMP_SPEED * JUMP_SPEED) - (2f * GRAVITY * deltaY);

        if (discriminant < 0f)
        {
            return false;
        }

        var sqrtDiscriminant = MathF.Sqrt(discriminant);
        minTime = (JUMP_SPEED - sqrtDiscriminant) / GRAVITY;
        maxTime = (JUMP_SPEED + sqrtDiscriminant) / GRAVITY;
        return maxTime > minTime;
    }

    public static bool TryComputeJumpTakeoffDistanceWindow
    (
        float     deltaY,
        float     horizontalSpeed,
        out float minDistance,
        out float maxDistance
    )
    {
        minDistance = 0f;
        maxDistance = 0f;

        if (horizontalSpeed <= 0.1f ||
            !TryComputeJumpClearanceTimeWindow(deltaY, out var minTime, out var maxTime))
        {
            return false;
        }

        minDistance = (horizontalSpeed * minTime) + COLLISION_SPHERE_RADIUS;
        maxDistance = horizontalSpeed * maxTime;
        return maxDistance > minDistance;
    }
}
