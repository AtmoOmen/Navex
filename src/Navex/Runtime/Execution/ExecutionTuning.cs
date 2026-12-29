namespace Navex.Runtime.Execution;

internal static class ExecutionTuning
{
    #region 常量

    public const float FINAL_STOP_RADIUS = 0.10f;

    public const float GROUND_LOOKAHEAD_DISTANCE = 1.25f;

    public const float MIN_GROUND_LOOKAHEAD_DISTANCE = 0.75f;

    public const float MAX_GROUND_LOOKAHEAD_DISTANCE = 2.0f;

    public const float AERIAL_LOOKAHEAD_DISTANCE = 2.0f;

    public const float MAX_AERIAL_LOOKAHEAD_DISTANCE = 3.5f;

    public const float LOOKAHEAD_TIME_SECONDS = 0.18f;

    public const float CORNER_CLAMP_ANGLE_RAD = 15f * (MathF.PI / 180f);

    public const float CORNER_CAPTURE_MIN_RADIUS = 0.15f;

    public const float CORNER_CAPTURE_MAX_RADIUS = 0.30f;

    public const float BOUNDARY_CAPTURE_MAX_RADIUS = 0.25f;

    public const float GROUND_STEP_UPWARD_TOLERANCE = 0.35f;

    public const double SNAG_TRIGGER_SECONDS = 0.15;

    public const double OBSTACLE_JUMP_COOLDOWN_SECONDS = 0.65;

    public const double WALL_SLIDE_HOLD_SECONDS = 0.20;

    public const float STUCK_MIN_PROGRESS = 0.20f;

    public const float STUCK_RECOVERY_DISTANCE = 2.0f;

    public const int MAX_STUCK_RETRIES = 3;

    public const float MIN_STUCK_DETECTION_SECONDS = 0.5f;

    public const float AVOIDANCE_BASE_RADIUS = 1.5f;

    public const float AVOIDANCE_RETRY_INCREMENT = 0.75f;

    public const double ACTION_TIMEOUT_SECONDS = 5.0;

    public const float MIN_GROUND_MOUNT_DISTANCE = 12.0f;

    public const float JUMP_ALIGNMENT_MAX_RAD = 35f * (MathF.PI / 180f);

    public const double JUMP_RUN_UP_TIMEOUT_SECONDS = 1.2;

    public const int MAX_JUMP_FAILURES = 1;

    public const float TRANSFER_ARRIVAL_RADIUS = 3.0f;

    #endregion
}
