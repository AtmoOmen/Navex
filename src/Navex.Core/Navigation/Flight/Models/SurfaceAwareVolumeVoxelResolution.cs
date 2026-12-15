using System.Numerics;

namespace Navex.Core.Navigation.Flight.Models;

public readonly record struct SurfaceAwareVolumeVoxelResolution
(
    ulong   Voxel,
    Vector3 SearchPoint,
    Vector3 SafePoint,
    float?  MinCandidateY,
    bool    UsedSurfaceAnchor
);
