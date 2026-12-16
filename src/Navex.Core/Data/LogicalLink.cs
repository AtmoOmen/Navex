using System.Numerics;

namespace Navex.Core.Data;

public readonly record struct LogicalLink
(
    int             ID,
    Vector3         Start,
    Vector3         End,
    LogicalLinkKind Kind,
    bool            Bidirectional,
    float           DistanceScale,
    float           FixedPenalty,
    uint            ConditionMask = 0
)
{
    public bool IsZeroDistanceCost =>
        DistanceScale <= 0f;

    public float EstimateCost()
    {
        var distance = Vector3.Distance(Start, End);
        return (distance * DistanceScale) + FixedPenalty;
    }
}
