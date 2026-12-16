using System.Numerics;
using System.Runtime.InteropServices;

namespace Navex.Core.Data.Flight;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct FlightPortal
(
    int     TargetNodeIndex,
    Vector3 PortalPoint,
    float   Cost
);
