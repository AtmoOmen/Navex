using System.Numerics;

namespace Navex.Core.Plan;

public readonly record struct NavigationStep
(
    NavigationActionKind Action,
    Vector3              Start,
    Vector3              End,
    float                Tolerance,
    int                  MetadataID   = 0,
    Vector3?             TriggerPoint = null
);
