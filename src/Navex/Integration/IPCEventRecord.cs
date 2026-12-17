namespace Navex.Integration;

public readonly record struct IPCEventRecord
(
    DateTime Timestamp,
    string   Method,
    string   Summary,
    double   ElapsedMs,
    bool     Succeeded
);
