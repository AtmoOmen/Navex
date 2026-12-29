namespace Navex.Runtime.Execution;

internal readonly record struct StepDriveResult
(
    bool    IsCompleted,
    bool    PauseStuckTimer,
    bool    StopExecution,
    string? RepathReason,
    bool    RepathWithAvoidance
)
{
    public static StepDriveResult Continue { get; } = new(false, false, false, null, false);

    public static StepDriveResult Completed { get; } = new(true, false, false, null, false);

    public static StepDriveResult PauseTimer { get; } = new(false, true, false, null, false);

    public static StepDriveResult Stop { get; } = new(false, true, true, null, false);

    public static StepDriveResult Repath
    (
        string reason,
        bool   withAvoidance
    ) =>
        new(false, true, false, reason, withAvoidance);
}
