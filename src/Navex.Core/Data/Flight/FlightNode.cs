using System.Numerics;
using System.Runtime.InteropServices;

namespace Navex.Core.Data.Flight;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct FlightNode
(
    int     L0Index,
    Vector3 Center,
    int     ComponentId,
    int     PortalStart,
    int     PortalCount
);
