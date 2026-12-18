namespace Navex.Core.Build.Worker;

public sealed record WorkerBuildMessage
(
    string                  Type,
    WorkerBuildProgress?    Progress,
    WorkerBuildStageResult? StageResult,
    WorkerBuildResponse?    Response
);
