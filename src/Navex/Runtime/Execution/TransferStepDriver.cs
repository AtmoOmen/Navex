using System.Numerics;
using Navex.Core.Plan;
using Navex.Core.World;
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

    public static bool IsTransferReached
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var dx = step.End.X - currentPos.X;
        var dz = step.End.Z - currentPos.Z;
        var dy = MathF.Abs(step.End.Y - currentPos.Y);

        if ((dx * dx) + (dz * dz) > ExecutionTuning.TRANSFER_ARRIVAL_RADIUS * ExecutionTuning.TRANSFER_ARRIVAL_RADIUS ||
            dy                    > ExecutionTuning.TRANSFER_ARRIVAL_RADIUS * 1.5f)
            return false;

        return Vector3.DistanceSquared(currentPos, step.Start) >= Vector3.DistanceSquared(currentPos, step.End) ||
               Vector3.DistanceSquared(step.Start, step.End)   <= ExecutionTuning.TRANSFER_ARRIVAL_RADIUS * ExecutionTuning.TRANSFER_ARRIVAL_RADIUS;
    }

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        if (IsTransferReached(step, currentPos))
        {
            Reset();
            return StepDriveResult.Completed;
        }

        if (context.GameControl.IsWarping() ||
            !context.Movement.NativeInputAllowed)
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

        context.DriveTo(target, currentPos, allowVertical);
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

        if (spec is not DirectionalCrossTransferSpec directional ||
            directional.ForwardDirection.LengthSquared() <= DIRECTION_EPSILON_SQ)
            return false;

        var dy = MathF.Abs(approachPoint.Y - currentPos.Y);

        if (dy > WorldCharacterPhysics.COLLISION_SPHERE_RADIUS)
            return false;

        var offset = currentPos - approachPoint;
        offset.Y = 0f;

        var forwardDist = Vector3.Dot(offset, directional.ForwardDirection);

        if (forwardDist < 0f)
            return false;

        var lateral = offset - (directional.ForwardDirection * forwardDist);
        return lateral.LengthSquared() <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;
    }

    private static bool IsWithinApproachPoint
    (
        Vector3 approachPoint,
        Vector3 currentPos,
        bool    allowVertical
    )
    {
        const float R_SQ = WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS;

        if (allowVertical)
            return Vector3.DistanceSquared(currentPos, approachPoint) <= R_SQ;

        var dx = approachPoint.X - currentPos.X;
        var dz = approachPoint.Z - currentPos.Z;
        return (dx * dx) + (dz * dz)                     <= R_SQ &&
               MathF.Abs(approachPoint.Y - currentPos.Y) <= WorldCharacterPhysics.MAX_CLIMB_HEIGHT;
    }

    #region 常量

    private const float DIRECTION_EPSILON_SQ = 1e-4f;

    #endregion
}
