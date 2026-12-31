using System.Numerics;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game.Scene.Links;
using Navex.Game.Scene.Links.Abstracts;
using Navex.Game.Scene.Links.Enums;
using Navex.Game.Scene.Links.Models;
using Navex.Game.Scene.Links.Specs;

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
        SeekingTrigger,
        InTransition
    }

    private TransferPhase phase;

    private bool crossApproachAligned;

    private int transitionRetryCount;

    public void Reset()
    {
        phase                = TransferPhase.None;
        crossApproachAligned = false;
        transitionRetryCount = 0;
    }

    public bool ShouldHandoffToTransfer
    (
        NavigationStep transferStep,
        Vector3        currentPos
    )
    {
        var spec           = ResolveSpec(transferStep.LinkID);
        var transitionKind = ResolveTransitionKind(transferStep.Action, spec);

        if (context.GameControl.IsInTransferTransition(transitionKind))
            return true;

        if (spec is EnterPointTransferSpec enterPoint &&
            (enterPoint.Trigger.IsInside(currentPos) ||
             (context.GameControl.IsFlying() &&
              IsReadyForAerialApproachHandoff(enterPoint.Trigger, currentPos))))
            return true;

        return IsTransferReached(transferStep, currentPos);
    }

    public StepDriveResult Drive
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        var spec           = ResolveSpec(step.LinkID);
        var transitionKind = ResolveTransitionKind(step.Action, spec);
        var inTransition   = context.GameControl.IsInTransferTransition(transitionKind);

        if (phase == TransferPhase.InTransition)
        {
            if (inTransition ||
                !context.GameControl.CanPlayerMove())
            {
                context.StopMovement();
                return StepDriveResult.PauseTimer;
            }

            if (IsTransferSettled(step, currentPos))
            {
                Reset();
                return StepDriveResult.Completed;
            }

            transitionRetryCount++;

            if (transitionRetryCount > MAX_TRANSITION_RETRIES)
            {
                Reset();
                return StepDriveResult.Repath("转移过渡结束后未到达目标区域", false);
            }

            phase                = TransferPhase.SeekingTrigger;
            crossApproachAligned = false;
            return StepDriveResult.PauseTimer;
        }

        if (IsTransferReached(step, currentPos))
        {
            Reset();
            return StepDriveResult.Completed;
        }

        if (inTransition)
        {
            phase = TransferPhase.InTransition;
            context.StopMovement();
            return StepDriveResult.PauseTimer;
        }

        context.GameControl.CancelAutoControl();
        phase = TransferPhase.SeekingTrigger;

        return spec switch
        {
            EnterPointTransferSpec enterPoint        => DriveEnterVolume(enterPoint, currentPos, allowVertical),
            DirectionalCrossTransferSpec directional => DriveDirectionalCross(step.Start, directional, currentPos, allowVertical),
            _                                        => DriveFallback(step, currentPos, allowVertical)
        };
    }

    private StepDriveResult DriveEnterVolume
    (
        EnterPointTransferSpec spec,
        Vector3                currentPos,
        bool                   allowVertical
    )
    {
        var trigger  = spec.Trigger;
        var aimPoint = trigger.ComputeInteriorAimPoint(currentPos, allowVertical);

        if (context.GameControl.IsFlying() &&
            IsHoveringOverOrInsideVolume(trigger, currentPos))
        {
            var descentTarget = trigger.IsInside(currentPos) ?
                                    trigger.Center :
                                    aimPoint;
            var dx = descentTarget.X - currentPos.X;
            var dz = descentTarget.Z - currentPos.Z;
            context.DriveDirection(new(dx, -1f, dz));
            return StepDriveResult.ContinueToward(descentTarget);
        }

        context.DriveTo(aimPoint, currentPos, allowVertical);
        return StepDriveResult.ContinueToward(aimPoint);
    }

    private StepDriveResult DriveDirectionalCross
    (
        Vector3                      approachPoint,
        DirectionalCrossTransferSpec spec,
        Vector3                      currentPos,
        bool                         allowVertical
    )
    {
        if (!crossApproachAligned &&
            ShouldEnterCrossTrigger(approachPoint, spec, currentPos, allowVertical))
            crossApproachAligned = true;

        var target = crossApproachAligned ?
                         spec.ComputeTriggerPoint() :
                         approachPoint;

        context.DriveTo(target, currentPos, allowVertical);
        return StepDriveResult.ContinueToward(target);
    }

    private StepDriveResult DriveFallback
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           allowVertical
    )
    {
        if (!crossApproachAligned &&
            IsWithinApproachPoint(step.Start, currentPos, allowVertical))
            crossApproachAligned = true;

        var target = crossApproachAligned ?
                         step.End :
                         step.Start;

        context.DriveTo(target, currentPos, allowVertical);
        return StepDriveResult.ContinueToward(target);
    }

    private TransferExecutionSpec? ResolveSpec
    (
        int linkID
    ) =>
        dataStore.CurrentLinkCatalog.TryGetDescriptor(linkID, out var descriptor) ?
            descriptor.Execution :
            null;

    private static TransferTransitionKind ResolveTransitionKind
    (
        NavigationActionKind   action,
        TransferExecutionSpec? spec
    )
    {
        if (spec != null)
            return spec.TransitionKind;

        return action switch
        {
            NavigationActionKind.Teleport    => TransferTransitionKind.Warp,
            NavigationActionKind.GimmickJump => TransferTransitionKind.GimmickJump,
            NavigationActionKind.ClientPath  => TransferTransitionKind.ClientPath,
            _                                => TransferTransitionKind.None
        };
    }

    private static bool IsReadyForAerialApproachHandoff
    (
        LayoutTriggerVolume trigger,
        Vector3             currentPos
    ) =>
        trigger.HasValidBounds                                            &&
        currentPos.X >= trigger.BoundsMin.X - AERIAL_HANDOFF_HORIZ_MARGIN &&
        currentPos.X <= trigger.BoundsMax.X + AERIAL_HANDOFF_HORIZ_MARGIN &&
        currentPos.Z >= trigger.BoundsMin.Z - AERIAL_HANDOFF_HORIZ_MARGIN &&
        currentPos.Z <= trigger.BoundsMax.Z + AERIAL_HANDOFF_HORIZ_MARGIN &&
        currentPos.Y >= trigger.BoundsMin.Y - AERIAL_HANDOFF_BELOW_MARGIN &&
        currentPos.Y <= trigger.BoundsMax.Y + AERIAL_HANDOFF_ABOVE_MARGIN;

    private static bool IsHoveringOverOrInsideVolume
    (
        LayoutTriggerVolume trigger,
        Vector3             currentPos
    )
    {
        if (trigger.IsInside(currentPos))
            return true;

        if (!trigger.HasValidBounds)
            return false;

        return currentPos.X >= trigger.BoundsMin.X &&
               currentPos.X <= trigger.BoundsMax.X &&
               currentPos.Z >= trigger.BoundsMin.Z &&
               currentPos.Z <= trigger.BoundsMax.Z &&
               currentPos.Y > trigger.BoundsMax.Y - HOVER_TOP_MARGIN;
    }

    private static bool IsTransferReached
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

    private static bool IsTransferSettled
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        if (IsTransferReached(step, currentPos))
            return true;

        var startDistSq = Vector3.DistanceSquared(currentPos, step.Start);
        var endDistSq   = Vector3.DistanceSquared(currentPos, step.End);

        return endDistSq < startDistSq &&
               endDistSq <= SETTLED_MAX_DISTANCE * SETTLED_MAX_DISTANCE;
    }

    private static bool ShouldEnterCrossTrigger
    (
        Vector3                      approachPoint,
        DirectionalCrossTransferSpec directional,
        Vector3                      currentPos,
        bool                         allowVertical
    )
    {
        if (IsWithinApproachPoint(approachPoint, currentPos, allowVertical))
            return true;

        if (directional.ForwardDirection.LengthSquared() <= DIRECTION_EPSILON_SQ)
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

    private const float HOVER_TOP_MARGIN = 0.35f;

    private const float AERIAL_HANDOFF_HORIZ_MARGIN = 2.0f;

    private const float AERIAL_HANDOFF_BELOW_MARGIN = 1.0f;

    private const float AERIAL_HANDOFF_ABOVE_MARGIN = 12.0f;

    private const float SETTLED_MAX_DISTANCE = 12.0f;

    private const int MAX_TRANSITION_RETRIES = 2;

    #endregion
}
