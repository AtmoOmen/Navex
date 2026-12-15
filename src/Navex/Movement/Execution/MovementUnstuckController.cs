using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Navex.Core.Build.Flight;
using Navex.Core.Extensions;
using Navex.Core.Geometry;
using Navex.Core.Navigation.Enums;
using Navex.Core.Navigation.Flight;
using Navex.Core.Navigation.Planning;
using Navex.Game;
using Navex.Hosting;
using Navex.Navigation;

namespace Navex.Movement.Execution;

internal sealed class MovementUnstuckController
(
    PluginConfigStore  configStore,
    ActiveNavmeshState navmeshState,
    GameControlService gameControl,
    ICondition         condition,
    IPluginLog         log
)
{
    private const double CHECK_EXPIRATION               = 1.0;
    private const double UNSTUCK_DURATION_SECONDS       = 1.0;
    private const float  MIN_MOVEMENT_DISTANCE          = 2.0f;
    private const float  MIN_RECOVERY_TARGET_DISTANCE   = 25f;
    private const float  MAX_RECOVERY_TARGET_DISTANCE   = 35f;
    private const int    RANDOM_TARGET_RESOLVE_ATTEMPTS = 12;

    private DateTime lastMovementTime    = DateTime.MinValue;
    private DateTime unstuckStartTime    = DateTime.MinValue;
    private DateTime lastCheckTime       = DateTime.MinValue;
    private DateTime lastJumpAttemptTime = DateTime.MinValue;
    private Vector3  lastPosition;
    private Vector3  recoveryTarget;

    public bool IsRunning { get; private set; }

    public bool SuspendsPathExecution => IsRunning;

    public void Reset()
    {
        lastMovementTime    = DateTime.MinValue;
        unstuckStartTime    = DateTime.MinValue;
        lastCheckTime       = DateTime.MinValue;
        lastJumpAttemptTime = DateTime.MinValue;
        lastPosition        = default;
        recoveryTarget      = default;
        IsRunning           = false;
    }

    public UnstuckUpdate Update
    (
        MovementExecutionContext context,
        bool                     suspended
    )
    {
        if (IsRunning)
            return UpdateRunning(context);

        var config = configStore.Current;

        if (!config.HandlePlayerStuck ||
            suspended                 ||
            !context.MovementAllowed  ||
            !context.HasRemainingWaypoints)
        {
            ResetTracking();
            return default;
        }

        var destination = ResolvePathGoal(context);
        var now         = DateTime.Now;

        if (now.Subtract(unstuckStartTime).TotalSeconds < config.UnstuckCooldownSeconds ||
            destination                                 == default)
        {
            lastCheckTime = DateTime.MinValue;
            return default;
        }

        var lastCheck = lastCheckTime;
        lastCheckTime = now;

        if (now.Subtract(lastCheck).TotalSeconds > CHECK_EXPIRATION)
        {
            lastPosition     = context.Player.Position;
            lastMovementTime = now;
            return default;
        }

        if (MeasureDistance(lastPosition, context.Player.Position, IsGroundSegment(context)) >= MIN_MOVEMENT_DISTANCE)
        {
            lastPosition     = context.Player.Position;
            lastMovementTime = now;
            return default;
        }

        if (now.Subtract(lastMovementTime).TotalSeconds <= config.UnstuckDetectionSeconds)
            return default;

        log.Warning
        (
            $"[自动防卡] 角色疑似卡住：阶段 = {context.Segment.Kind}，位移 = {MeasureDistance(lastPosition, context.Player.Position, IsGroundSegment(context)):f2} 米，持续时长 = {now.Subtract(lastMovementTime).TotalSeconds:f2} 秒"
        );

        if (now.Subtract(lastJumpAttemptTime).TotalSeconds > config.UnstuckCooldownSeconds * 2.0 &&
            CanAttemptJump(context))
        {
            lastMovementTime    = now;
            lastJumpAttemptTime = now;
            lastPosition        = context.Player.Position;
            log.Information("[自动防卡] 优先尝试跳跃脱困");
            return new(BuildRecoveryCommand(context, ResolvePathGoal(context), false, true));
        }

        if (navmeshState.Planner is not { } planner ||
            !TryResolveRecoveryTarget(planner, context.Player.Position, IsFlightSegment(context), out recoveryTarget))
        {
            log.Warning("[自动防卡] 未找到可用的随机脱困目标点，本次跳过位移脱困");
            lastMovementTime = now;
            lastPosition     = context.Player.Position;
            return default;
        }

        IsRunning        = true;
        unstuckStartTime = now;
        log.Information($"[自动防卡] 开始随机位移脱困：目标点 = {recoveryTarget:f3}");
        return new(BuildRecoveryCommand(context, recoveryTarget, IsFlightSegment(context), false), true);
    }

    internal static bool TryResolveRecoveryTarget
    (
        RoutePlanner planner,
        Vector3      origin,
        bool         fly,
        out Vector3  target
    )
    {
        target = default;

        for (var attempt = 0; attempt < RANDOM_TARGET_RESOLVE_ATTEMPTS; attempt++)
        {
            var candidate = fly ?
                                ResolveRandomFlightTarget(planner, origin) :
                                ResolveRandomGroundTarget(planner, origin);
            if (candidate is not { } resolved)
                continue;

            target = resolved;
            return true;
        }

        return false;
    }

    private UnstuckUpdate UpdateRunning
    (
        MovementExecutionContext context
    )
    {
        if (DateTime.Now.Subtract(unstuckStartTime).TotalSeconds > UNSTUCK_DURATION_SECONDS)
        {
            StopRunning();
            log.Information($"[自动防卡] 随机位移脱困结束，准备从当前位置重新算路：目标 = {context.Plan.RequestedDestination:f3}");
            return new(RequestRepath: true);
        }

        return new(BuildRecoveryCommand(context, recoveryTarget, IsFlightSegment(context), false), true);
    }

    private static MovementFrameCommand BuildRecoveryCommand
    (
        MovementExecutionContext context,
        Vector3                  desired,
        bool                     allowVerticalControl,
        bool                     requestJump
    )
    {
        var delta = desired - context.Player.Position;
        return new
        (
            desired,
            true,
            allowVerticalControl,
            context.Config.AlignCameraToMovement,
            Angle.FromDirectionXZ(delta) + 180.Degrees(),
            context.Config.AlignCameraHeight.Degrees(),
            requestJump,
            false,
            default
        );
    }

    private void StopRunning()
    {
        IsRunning     = false;
        lastCheckTime = DateTime.MinValue;
        lastPosition  = default;
    }

    private void ResetTracking()
    {
        lastCheckTime    = DateTime.MinValue;
        lastMovementTime = DateTime.MinValue;
        lastPosition     = default;
    }

    private static Vector3? ResolveRandomGroundTarget
    (
        RoutePlanner planner,
        Vector3      origin
    )
    {
        var radius = RandomDistance();
        var target = planner.FindRandomPointOnMeshAroundCircle(origin, radius, false);
        return target is { } resolved &&
               IsValidRecoveryTarget(origin, resolved, true) ?
                   resolved :
                   null;
    }

    private static Vector3? ResolveRandomFlightTarget
    (
        RoutePlanner planner,
        Vector3      origin
    )
    {
        var volume = planner.VolumeQuery?.Volume;
        if (volume == null)
            return null;

        var radius         = RandomDistance();
        var verticalOffset = (Random.Shared.NextSingle() * 16f) - 8f;
        var angle          = Random.Shared.NextSingle() * MathF.Tau;
        var sample         = origin + new Vector3(MathF.Cos(angle) * radius, verticalOffset, MathF.Sin(angle) * radius);
        var voxel          = planner.FindNearestVolumeVoxel(sample, 4f, 4f);
        if (voxel == VoxelMap.INVALID_VOXEL)
            return null;

        var target = VoxelSearch.FindClosestVoxelPoint(volume, voxel, sample);
        return IsValidRecoveryTarget(origin, target, false) ?
                   target :
                   null;
    }

    private static float RandomDistance() =>
        (Random.Shared.NextSingle() * (MAX_RECOVERY_TARGET_DISTANCE - MIN_RECOVERY_TARGET_DISTANCE)) + MIN_RECOVERY_TARGET_DISTANCE;

    private static bool IsValidRecoveryTarget
    (
        Vector3 origin,
        Vector3 target,
        bool    flatten
    )
    {
        var delta = target - origin;
        return flatten ?
                   new Vector2(delta.X, delta.Z).Length() >= MIN_RECOVERY_TARGET_DISTANCE :
                   delta.Length()                         >= MIN_RECOVERY_TARGET_DISTANCE;
    }

    private static Vector3 ResolvePathGoal
    (
        MovementExecutionContext context
    ) =>
        context.ActiveWaypoint ?? context.Plan.FinalDestination;

    private static bool IsGroundSegment
    (
        MovementExecutionContext context
    ) =>
        context.Segment.Kind == NavigationSegmentKind.GroundTraverse;

    private static bool IsFlightSegment
    (
        MovementExecutionContext context
    ) =>
        context.Segment.Kind == NavigationSegmentKind.FlightTraverse;

    private static float MeasureDistance
    (
        Vector3 from,
        Vector3 to,
        bool    flatten
    )
    {
        var delta = to - from;
        return flatten ?
                   new Vector2(delta.X, delta.Z).Length() :
                   delta.Length();
    }

    private bool CanAttemptJump
    (
        MovementExecutionContext context
    )
    {
        if (!IsGroundSegment(context)         ||
            condition[ConditionFlag.InFlight] ||
            condition[ConditionFlag.Diving]   ||
            condition[ConditionFlag.Jumping])
            return false;

        return gameControl.CanJump();
    }
}
