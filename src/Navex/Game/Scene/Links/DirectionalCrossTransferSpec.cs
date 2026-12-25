using System.Numerics;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Game.Scene.Links;

public sealed record DirectionalCrossTransferSpec
(
    Vector3 TriggerCenter,
    Vector3 ForwardDirection
) : TransferExecutionSpec
{
    public Vector3 ComputeApproachPoint() =>
        ForwardDirection.LengthSquared() > 1e-4f ?
            TriggerCenter - (ForwardDirection * APPROACH_OFFSET) :
            TriggerCenter;

    public Vector3 ComputeTriggerPoint() =>
        ForwardDirection.LengthSquared() > 1e-4f ?
            TriggerCenter + (ForwardDirection * TRIGGER_OFFSET) :
            TriggerCenter;

    #region 常量

    private const float APPROACH_OFFSET = 2.3f;

    private const float TRIGGER_OFFSET = 0.5f;

    #endregion
}
