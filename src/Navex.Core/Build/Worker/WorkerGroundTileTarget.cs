using Navex.Core.Build.Ground;

namespace Navex.Core.Build.Worker;

public readonly record struct WorkerGroundTileTarget
(
    int            TileIndex,
    GroundTileHash Hash
);
