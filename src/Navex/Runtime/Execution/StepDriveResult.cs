namespace Navex.Runtime.Execution;

internal readonly record struct StepDriveResult
(
    bool    PauseStuckTimer,
    bool    StopExecution,
    string? RepathReason,
    bool    RepathWithAvoidance
)
{
    public static StepDriveResult Continue { get; } = new(false, false, null, false);

    public static StepDriveResult PauseTimer { get; } = new(true, false, null, false);

    public static StepDriveResult Stop { get; } = new(true, true, null, false);

    public static StepDriveResult Repath
    (
        string reason,
        bool   withAvoidance
    ) =>
        new(true, false, reason, withAvoidance);
}
