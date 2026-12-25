using System.Numerics;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links;

public sealed record EnterPointTransferSpec
(
    Vector3 TriggerPoint
) : TransferExecutionSpec;
