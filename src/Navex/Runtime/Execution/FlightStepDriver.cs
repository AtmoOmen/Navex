using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Navex.Core.Plan;
using Navex.Core.World;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class FlightStepDriver
(
    StepDriveContext context,
    IPluginLog       log
)
{
    private long takeoffStartTimestamp;

    private bool takeoffRequestedInAir;

    public int TakeoffFailCount { get; private set; }

    public void ResetStepState()
    {
        takeoffStartTimestamp = 0;
        takeoffRequestedInAir = false;
        TakeoffFailCount      = 0;
    }

    public StepDriveResult DriveTakeoff
    (
        NavigationStep step,
        Vector3        currentPos,
        bool           isFinalStep
    )
    {
        var gameControl = context.GameControl;

        if (gameControl.IsFlying())
        {
            takeoffStartTimestamp = 0;
            takeoffRequestedInAir = false;

            if (!isFinalStep)
            {
                context.StopMovement();
                return StepDriveResult.Completed;
            }

            if (Vector3.DistanceSquared(currentPos, step.End) <= ExecutionTuning.FINAL_STOP_RADIUS * ExecutionTuning.FINAL_STOP_RADIUS)
            {
                context.StopMovement();
                return StepDriveResult.Completed;
            }

            context.DriveTo(step.End, currentPos, true);
            return StepDriveResult.Continue;
        }

        context.StopMovement();

        if (gameControl.IsDiving())
            return StepDriveResult.Repath("飞行或起飞阶段处于潜水状态", false);

        var status = GameControlService.GetFlightAllowedStatus();

        if (status == Control.FlightAllowedStatus.NotMounted)
        {
            takeoffStartTimestamp = 0;
            takeoffRequestedInAir = false;
            return StepDriveResult.PauseTimer;
        }

        if (status != Control.FlightAllowedStatus.CanFly)
        {
            log.Warning($"[FlightStepDriver] 当前状态无法起飞，中止飞行路径: Status={status}");
            return StepDriveResult.Stop;
        }

        var now = Stopwatch.GetTimestamp();

        if (takeoffStartTimestamp == 0)
            takeoffStartTimestamp = now;
        else if (Stopwatch.GetElapsedTime(takeoffStartTimestamp, now).TotalSeconds >= ExecutionTuning.ACTION_TIMEOUT_SECONDS)
        {
            takeoffStartTimestamp = 0;
            takeoffRequestedInAir = false;
            TakeoffFailCount++;
            return StepDriveResult.Repath("起飞超时", true);
        }

        if (gameControl.IsSwimming() ||
            gameControl.IsMidAirJump())
        {
            if (!takeoffRequestedInAir &&
                GameControlService.TryStartFlight())
                takeoffRequestedInAir = true;

            return StepDriveResult.Continue;
        }

        takeoffRequestedInAir = false;
        context.TryExecuteJump();
        return StepDriveResult.Continue;
    }

    public StepDriveResult DriveLand
    (
        NavigationStep step,
        Vector3        currentPos
    )
    {
        var gameControl  = context.GameControl;
        var groundTarget = SampleGroundTarget(step.End);
        var dx           = groundTarget.X - currentPos.X;
        var dz           = groundTarget.Z - currentPos.Z;
        var horizSq      = (dx * dx)      + (dz * dz);

        if (!gameControl.IsFlying())
        {
            var dy = MathF.Abs(groundTarget.Y - currentPos.Y);

            if (horizSq <= WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS &&
                dy      <= WorldCharacterPhysics.CHARACTER_HEIGHT)
            {
                context.StopMovement();
                return StepDriveResult.Completed;
            }

            const float MAX_WALK_DIST = ExecutionTuning.GROUND_LOOKAHEAD_DISTANCE * 4f;

            if (horizSq > MAX_WALK_DIST                          * MAX_WALK_DIST ||
                dy      > WorldCharacterPhysics.CHARACTER_HEIGHT * 2f)
                return StepDriveResult.Repath("降落阶段提前触地且偏离目标过远", false);

            context.DriveTo(groundTarget, currentPos, false);
            return StepDriveResult.Continue;
        }

        if (horizSq > WorldCharacterPhysics.COLLISION_SPHERE_RADIUS * WorldCharacterPhysics.COLLISION_SPHERE_RADIUS)
        {
            var approachTarget = groundTarget with
            {
                Y = MathF.Max(currentPos.Y, groundTarget.Y + WorldCharacterPhysics.COLLISION_SPHERE_CENTER_Y)
            };
            context.DriveTo(approachTarget, currentPos, true);
            return StepDriveResult.Continue;
        }

        context.DriveDirection(new(dx, -1f, dz));
        return StepDriveResult.Continue;
    }

    private static Vector3 SampleGroundTarget
    (
        Vector3 point
    )
    {
        if (GameCollisionService.IsWithinSafeStreamingRadius(point) &&
            GameCollisionService.TrySampleGroundHeight(point, out var groundY))
        {
            return point with
            {
                Y = groundY
            };
        }

        return point;
    }
}
