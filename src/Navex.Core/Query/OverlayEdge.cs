using System.Numerics;
using Navex.Core.Data;

namespace Navex.Core.Query;

internal readonly record struct OverlayEdge<TNode>
(
    TNode       TargetNode,
    Vector3     EntryPoint,
    Vector3     ExitPoint,
    LogicalLink Link,
    float       Cost
) where TNode : notnull;
