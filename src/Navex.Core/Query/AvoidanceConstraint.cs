using System.Numerics;

namespace Navex.Core.Query;

public readonly record struct AvoidanceConstraint
(
    Vector3 Center,
    float   Radius
)
{
    public bool IsActive =>
        Radius > 0f;
}
