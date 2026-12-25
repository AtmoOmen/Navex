using System.Numerics;
using Navex.Core.Plan;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Abstracts;

namespace Navex.Runtime.Execution;

internal sealed class TransferStepDriver
(
    StepDriveContext context,
    NavDataStore     dataStore
)
{
    private enum TransferPhase
    {
        None,
        Approaching,
        Triggering,
        WaitingTransition
    }

    private TransferPhase phase;

    public void Reset() =>
        phase = TransferPhase.None;

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        if (!context.Movement.NativeInputAllowed)
        {
            phase = TransferPhase.WaitingTransition;
            context.StopMovement();
            return StepDriveResult.PauseTimer;
        }

        if (phase is TransferPhase.None or TransferPhase.WaitingTransition)
            phase = TransferPhase.Approaching;

        var spec = dataStore.CurrentLinkCatalog.TryGetDescriptor(step.LinkID, out var descriptor) ?
                       descriptor.Execution :
                       null;

        var triggerTarget = spec switch
        {
            DirectionalCrossTransferSpec directional => directional.ComputeTriggerPoint(),
            EnterPointTransferSpec enterPoint        => enterPoint.TriggerPoint,
            _                                        => step.End
        };

        if (phase == TransferPhase.Approaching &&
            ShouldEnterTriggerPhase(step.Start, spec, currentPos, allowVertical))
            phase = TransferPhase.Triggering;

        var target = phase == TransferPhase.Triggering ?
                         triggerTarget :
                         step.Start;

        context.DriveTo(target, allowVertical);
        return StepDriveResult.Continue;
    }

    private static bool ShouldEnterTriggerPhase
    (
        Vector3                approachPoint,
        TransferExecutionSpec? spec,
        Vector3                currentPos,
        bool                   allowVertical
    )
    {
        if (IsWithinApproachPoint(approachPoint, currentPos, allowVertical))
            return true;

        if (spec is DirectionalCrossTransferSpec directional &&
            directional.ForwardDirection.LengthSquared() > 1e-4f)
        {
            var dy = MathF.Abs(approachPoint.Y - currentPos.Y);

            if (dy <= APPROACH_MAX_DY)
            {
                var offset = currentPos - approachPoint;
                offset.Y = 0f;

                var forwardDist = Vector3.Dot(offset, directional.ForwardDirection);

                if (forwardDist >= 0f)
                {
                    var lateral = offset - (directional.ForwardDirection * forwardDist);

                    if (lateral.LengthSquared() <= APPROACH_RADIUS_SQ)
                        return true;
                }
            }
        }

        return false;
    }

    private static bool IsWithinApproachPoint
    (
        Vector3 approachPoint,
        Vector3 currentPos,
        bool    allowVertical
    )
    {
        if (allowVertical)
            return Vector3.DistanceSquared(currentPos, approachPoint) <= APPROACH_RADIUS_SQ;

        var dx = approachPoint.X - currentPos.X;
        var dz = approachPoint.Z - currentPos.Z;
        return (dx * dx) + (dz * dz)                     <= APPROACH_RADIUS_SQ &&
               MathF.Abs(approachPoint.Y - currentPos.Y) <= APPROACH_MAX_DY;
    }

    #region 常量

    private const float APPROACH_RADIUS_SQ = 0.6f * 0.6f;

    private const float APPROACH_MAX_DY = 0.6f;

    #endregion
}
