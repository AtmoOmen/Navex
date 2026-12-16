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

    public const float MAX_WALKABLE_SLOPE_DEG = 55.1f;
}
