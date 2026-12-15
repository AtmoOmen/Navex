using System.Numerics;

namespace Navex.Core.Navigation.Flight.Models;

public readonly record struct VolumeNeighbourEvaluation
(
    ulong   Voxel,
    int     BestParentIndex,
    Vector3 BestPosition,
    float   BestScore
);
