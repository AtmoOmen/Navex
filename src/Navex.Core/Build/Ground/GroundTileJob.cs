using Navex.Core.Build.Models;
using Navex.Core.Data;
using Navex.Core.Geometry;

namespace Navex.Core.Build.Ground;

public readonly record struct GroundTileJob
(
    MeshPart     Part,
    MeshInstance Instance,
    AABB         WorldBounds,
    ContentHash  PartHash
);
