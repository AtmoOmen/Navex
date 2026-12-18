namespace Navex.Core.Build.Worker;

public sealed record WorkerBuildProgress
(
    BuildTargetKind Stage,
    double          Progress
);
