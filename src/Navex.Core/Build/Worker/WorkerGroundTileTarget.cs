using Navex.Core.Data;

namespace Navex.Core.Build.Worker;

public readonly record struct WorkerGroundTileTarget
(
    int         TileIndex,
    ContentHash Hash
);
