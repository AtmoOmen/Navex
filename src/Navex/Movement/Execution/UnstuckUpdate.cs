namespace Navex.Movement.Execution;

internal readonly record struct UnstuckUpdate
(
    MovementFrameCommand? OverrideCommand      = null,
    bool                  SuspendPathExecution = false,
    bool                  RequestRepath        = false
);
