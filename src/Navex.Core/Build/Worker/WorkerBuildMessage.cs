namespace Navex.Core.Build.Worker;

public sealed record WorkerBuildMessage
(
    string               Type,
    WorkerBuildProgress? Progress,
    WorkerBuildResponse? Response
);
