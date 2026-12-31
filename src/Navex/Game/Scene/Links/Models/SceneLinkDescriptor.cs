using System.Numerics;
using Navex.Core.Data;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links.Models;

public sealed record SceneLinkDescriptor
(
    string                 StableKey,
    Vector3                Start,
    Vector3                End,
    LogicalLinkKind        Kind,
    NavigationDomainMask   Domains,
    bool                   Bidirectional,
    float                  DistanceScale,
    float                  FixedPenalty,
    ILinkCondition?        Condition = null,
    TransferExecutionSpec? Execution = null
);
