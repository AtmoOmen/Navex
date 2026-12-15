using System.Collections.Frozen;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Navex.Core.Build;
using Navex.Core.Extensions;
using Navex.Core.Navigation.Enums;
using Navex.Core.Navigation.Planning;
using Navex.Game;
using Navex.Hosting;
using Navex.Movement.Drivers;
using Navex.Movement.Planning;
using Navex.Navigation;

namespace Navex.Movement.Execution;

public sealed class MovementPlanExecutor : IDisposable
{
    private const float TAKEOFF_RESUME_DELTA_Y = 0.1f;

    private static readonly FrozenSet<ConditionFlag> RepathConditions =
    [
        ConditionFlag.WatchingCutscene,
        ConditionFlag.Unknown101
    ];

    private readonly PluginConfigStore         configStore;
    private readonly ActiveNavmeshState        navmeshState;
    private readonly GameWorldState            worldState;
    private readonly GameControlService        gameControl;
    private readonly CameraAlignmentHook       camera;
    private readonly MovementInputHook         movement;
    private readonly MovementUnstuckController unstuck;
    private readonly TraverseDriver            traverseDriver;
    private readonly TakeoffDriver             takeoffDriver;
    private readonly ICondition                condition;
    private readonly IPluginLog                log;

    private MovementPlan?           activePlan;
    private int                     activeSegmentIndex;
    private int[]                   segmentWaypointIndices = [];
    private IMovementSegmentDriver? activeDriver;
    private DateTime                nextJump;
    private Vector3?                previousPosition;
    private float                   activeDestinationTolerance = 0.05f;

    public bool MovementAllowed { get; set; } = true;

    public float Tolerance => IsRunning ?
                                  activeDestinationTolerance :
                                  configStore.Current.PathTolerance;

    public bool IsRunning => activePlan != null;

    public bool IsUnstucking => unstuck.IsRunning;

    public List<Vector3> Waypoints => CollectWaypoints();

    internal event Action<MovementFailureContext>? OnMovementFailure;

    internal MovementPlanExecutor
    (
        PluginConfigStore         configStore,
        ActiveNavmeshState        navmeshState,
        GameWorldState            worldState,
        GameControlService        gameControl,
        CameraAlignmentHook       camera,
        MovementInputHook         movement,
        MovementUnstuckController unstuck,
        TraverseDriver            traverseDriver,
        TakeoffDriver             takeoffDriver,
        ICondition                condition,
        IPluginLog                log
    )
    {
        this.configStore           = configStore;
        this.navmeshState          = navmeshState;
        this.worldState            = worldState;
        this.gameControl           = gameControl;
        this.camera                = camera;
        this.movement              = movement;
        this.unstuck               = unstuck;
        this.traverseDriver        = traverseDriver;
        this.takeoffDriver         = takeoffDriver;
        this.condition             = condition;
        this.log                   = log;
        activeDestinationTolerance = this.configStore.Current.PathTolerance;

        this.navmeshState.Changed      += OnNavmeshChanged;
        this.condition.ConditionChange += OnConditionChange;
        OnNavmeshChanged(this.navmeshState.Navmesh, this.navmeshState.Planner);
    }

    public void Dispose()
    {
        ResetControllers();
        navmeshState.Changed      -= OnNavmeshChanged;
        condition.ConditionChange -= OnConditionChange;
    }

    public void Update()
    {
        var player = worldState.LocalPlayer;
        if (player == null)
            return;

        var frameCurrentPosition  = player.Position;
        var framePreviousPosition = previousPosition ?? frameCurrentPosition;

        if (activePlan == null)
        {
            previousPosition = frameCurrentPosition;
            unstuck.Reset();
            ResetControllers();
            return;
        }

        var pathSuspended = unstuck.SuspendsPathExecution;
        SyncActiveDriver(player, framePreviousPosition);

        if (!pathSuspended)
            AdvanceCompletedSegments(player, framePreviousPosition);

        if (activePlan == null)
        {
            previousPosition = frameCurrentPosition;
            unstuck.Reset();
            ResetControllers();
            return;
        }

        SyncActiveDriver(player, framePreviousPosition);

        if (configStore.Current.CancelMoveOnUserInput &&
            movement.UserInput)
        {
            Stop();
            previousPosition = frameCurrentPosition;
            return;
        }

        var context       = BuildContext(player, framePreviousPosition);
        var unstuckUpdate = unstuck.Update(context, SuspendsUnstuck());

        if (unstuckUpdate.RequestRepath)
        {
            Fail(MovementFailureReason.RepathRequiredAfterUnstuck);
            previousPosition = frameCurrentPosition;
            return;
        }

        if (unstuckUpdate.SuspendPathExecution ||
            unstuck.SuspendsPathExecution)
        {
            gameControl.ResetAFKTime();
            if (unstuckUpdate.OverrideCommand is { } overrideCommand)
                ApplyFrameCommand(overrideCommand, frameCurrentPosition);
            previousPosition = frameCurrentPosition;
            return;
        }

        gameControl.ResetAFKTime();
        var update = activeDriver!.Update(context);

        if (update.ActiveWaypointIndex is { } nextWaypointIndex)
            segmentWaypointIndices[activeSegmentIndex] = Math.Clamp(nextWaypointIndex, 0, activePlan!.Segments[activeSegmentIndex].Waypoints.Count);

        if (update.Failure is { } failure)
        {
            Stop();
            OnMovementFailure?.Invoke(failure);
            return;
        }

        ApplyFrameCommand(unstuckUpdate.OverrideCommand ?? update.Command, frameCurrentPosition);
        previousPosition = frameCurrentPosition;
    }

    internal void Execute
    (
        MovementPlan plan
    )
    {
        Stop();
        if (plan.Segments.Count == 0)
            return;

        activePlan                 = plan;
        activeSegmentIndex         = 0;
        segmentWaypointIndices     = new int[plan.Segments.Count];
        activeDestinationTolerance = plan.DestinationTolerance;
        previousPosition           = worldState.LocalPlayer?.Position;
        unstuck.Reset();
        EnterCurrentSegment(previousPosition);
    }

    public void Move
    (
        List<Vector3> waypoints,
        bool          ignoreDeltaY,
        float         destTolerance = 0,
        Vector3?      goalPosition  = null,
        float?        tolerance     = null
    )
    {
        if (waypoints.Count == 0)
        {
            Stop();
            return;
        }

        var requestedMode = ignoreDeltaY ?
                                NavigationMode.Ground :
                                NavigationMode.Flight;
        var resolvedGoal = goalPosition ?? waypoints[^1];
        var resolvedDestinationTolerance = destTolerance > 0 ?
                                               destTolerance :
                                               tolerance ?? configStore.Current.PathTolerance;
        var segments       = new List<MovementSegment>();
        var playerPosition = worldState.LocalPlayer?.Position;
        var normalizedWaypoints = requestedMode == NavigationMode.Flight &&
                                  !IsAirborne ?
                                      FlightWaypointNormalizer.NormalizeForTakeoff(waypoints, playerPosition ?? waypoints[0]) :
                                      [.. waypoints];

        if (requestedMode == NavigationMode.Flight &&
            !IsAirborne)
        {
            segments.Add
            (
                new()
                {
                    Kind                = NavigationSegmentKind.Takeoff,
                    NavigationMode      = NavigationMode.Flight,
                    CompletionTolerance = 0
                }
            );
        }

        segments.Add
        (
            requestedMode == NavigationMode.Flight ?
                new MovementSegment
                {
                    Kind                = NavigationSegmentKind.FlightTraverse,
                    NavigationMode      = NavigationMode.Flight,
                    CompletionTolerance = 0,
                    StartPosition       = playerPosition ?? normalizedWaypoints[0],
                    Waypoints           = normalizedWaypoints
                } :
                new MovementSegment
                {
                    Kind                = NavigationSegmentKind.GroundTraverse,
                    NavigationMode      = NavigationMode.Ground,
                    CompletionTolerance = 0,
                    StartPosition       = playerPosition ?? normalizedWaypoints[0],
                    Waypoints           = normalizedWaypoints
                }
        );

        Execute
        (
            new()
            {
                RequestedMode        = requestedMode,
                RequestedDestination = resolvedGoal,
                FinalDestination     = waypoints[^1],
                DestinationTolerance = resolvedDestinationTolerance,
                Segments             = segments
            }
        );
    }

    public void Stop()
    {
        ExitCurrentSegment(previousPosition);
        activePlan                 = null;
        activeSegmentIndex         = 0;
        segmentWaypointIndices     = [];
        activeDestinationTolerance = configStore.Current.PathTolerance;
        unstuck.Reset();
        ResetControllers();
    }

    private void AdvanceCompletedSegments
    (
        IPlayerCharacter player,
        Vector3?         prevPosition
    )
    {
        while (activePlan != null)
        {
            var context = BuildContext(player, prevPosition);
            if (!activeDriver!.ShouldAdvance(context))
                return;

            ExitCurrentSegment(prevPosition);
            activeSegmentIndex++;

            if (activeSegmentIndex >= activePlan.Segments.Count)
            {
                Stop();
                return;
            }

            EnterCurrentSegment(prevPosition);
        }
    }

    private void EnterCurrentSegment
    (
        Vector3? prevPosition
    )
    {
        if (activePlan == null)
            return;

        var context = BuildContextForCurrentSegment(prevPosition);
        activeDriver = ResolveDriver(context);
        unstuck.Reset();
        activeDriver.Enter(context);
        ConsumeInitialWaypoints(prevPosition);
    }

    private void ExitCurrentSegment
    (
        Vector3? prevPosition
    )
    {
        if (activePlan         == null ||
            activeDriver       == null ||
            activeSegmentIndex >= activePlan.Segments.Count)
            return;

        activeDriver.Exit(BuildContextForCurrentSegment(prevPosition));
        activeDriver = null;
    }

    private void SyncActiveDriver
    (
        IPlayerCharacter player,
        Vector3?         prevPosition
    )
    {
        if (activePlan         == null ||
            activeSegmentIndex >= activePlan.Segments.Count)
            return;

        var desiredDriver = ResolveDriver(BuildContext(player, prevPosition));
        if (ReferenceEquals(activeDriver, desiredDriver))
            return;

        SwitchDriver(desiredDriver, prevPosition);
    }

    private void SwitchDriver
    (
        IMovementSegmentDriver driver,
        Vector3?               prevPosition
    )
    {
        if (activePlan == null)
            return;

        activeDriver?.Exit(BuildContextForCurrentSegment(prevPosition));

        activeDriver = driver;
        unstuck.Reset();
        activeDriver.Enter(BuildContextForCurrentSegment(prevPosition));
    }

    private MovementExecutionContext BuildContext
    (
        IPlayerCharacter player,
        Vector3?         prevPosition
    ) =>
        new()
        {
            Config                 = configStore.Current,
            Player                 = player,
            Planner                = navmeshState.Planner,
            Plan                   = activePlan!,
            SegmentIndex           = activeSegmentIndex,
            Segment                = activePlan!.Segments[activeSegmentIndex],
            ActiveWaypointIndex    = segmentWaypointIndices[activeSegmentIndex],
            SegmentWaypointIndices = segmentWaypointIndices,
            MovementAllowed        = MovementAllowed,
            IsClientPathActive     = condition.Any(ConditionFlag.Jumping61, ConditionFlag.Unknown101),
            PreviousPosition       = prevPosition
        };

    private MovementExecutionContext BuildContextForCurrentSegment
    (
        Vector3? prevPosition
    )
    {
        var player = worldState.LocalPlayer ?? throw new InvalidOperationException("本地玩家不存在，无法构建移动上下文");
        return BuildContext(player, prevPosition);
    }

    private void ConsumeInitialWaypoints
    (
        Vector3? prevPosition
    )
    {
        if (activePlan         == null ||
            activeSegmentIndex >= activePlan.Segments.Count)
            return;

        var context = BuildContextForCurrentSegment(prevPosition);
        var nextWaypointIndex = context.Segment.Kind switch
        {
            NavigationSegmentKind.GroundTraverse => WaypointProgression.ConsumeGroundWaypoints(context),
            NavigationSegmentKind.FlightTraverse => WaypointProgression.ConsumeFlightWaypoints(context),
            _                                    => -1
        };

        if (nextWaypointIndex >= 0)
            segmentWaypointIndices[activeSegmentIndex] = Math.Clamp(nextWaypointIndex, 0, context.WaypointCount);
    }

    private IMovementSegmentDriver ResolveDriver
    (
        MovementExecutionContext context
    )
    {
        if (context.Segment.Kind == NavigationSegmentKind.FlightTraverse &&
            !IsAirborne                                                  &&
            context.TryGetFirstElevatedRemainingWaypoint(TAKEOFF_RESUME_DELTA_Y, out _))
            return takeoffDriver;

        return context.Segment.Kind == NavigationSegmentKind.Takeoff ?
                   takeoffDriver :
                   traverseDriver;
    }

    private void ApplyFrameCommand
    (
        MovementFrameCommand command,
        Vector3              currentPosition
    )
    {
        movement.Enabled              = command.MovementEnabled || command.EnableFacingAlign;
        movement.AllowVerticalControl = command.AllowVerticalControl;
        movement.DesiredPosition      = command.DesiredPosition;
        movement.EnableFacingAlign    = command.EnableFacingAlign;
        movement.DesiredFacing        = command.DesiredFacing;

        camera.Enabled         = command.EnableCameraAlign;
        camera.SpeedH          = camera.SpeedV = 360.Degrees();
        camera.DesiredAzimuth  = command.DesiredAzimuth;
        camera.DesiredAltitude = command.DesiredAltitude;

        if (command.RequestJump)
            ExecuteJump();

        if (!command.MovementEnabled)
            movement.DesiredPosition = currentPosition;
    }

    private void ResetControllers()
    {
        movement.Enabled           = false;
        movement.EnableFacingAlign = false;
        movement.DesiredFacing     = default;
        camera.Enabled             = false;
        camera.SpeedH              = camera.SpeedV = default;
        if (worldState.LocalPlayer is { } player)
            movement.DesiredPosition = player.Position;
    }

    private void Fail
    (
        MovementFailureReason reason
    )
    {
        if (activePlan == null)
            return;

        var activeWaypoint = ResolveActiveWaypoint();
        var context = new MovementFailureContext
        (
            reason,
            activePlan.RequestedMode,
            activePlan.Segments[activeSegmentIndex].Kind,
            activePlan.RequestedDestination,
            activePlan.DestinationTolerance,
            activeWaypoint
        );

        Stop();
        OnMovementFailure?.Invoke(context);
    }

    private Vector3 ResolveActiveWaypoint()
    {
        if (activePlan == null)
            return default;

        for (var i = activeSegmentIndex; i < activePlan.Segments.Count; i++)
        {
            var segment       = activePlan.Segments[i];
            var waypointIndex = segmentWaypointIndices[i];
            if (waypointIndex < segment.Waypoints.Count)
                return segment.Waypoints[waypointIndex];
        }

        return activePlan.FinalDestination;
    }

    private List<Vector3> CollectWaypoints()
    {
        if (activePlan == null)
            return [];

        List<Vector3> result = [];

        for (var i = activeSegmentIndex; i < activePlan.Segments.Count; i++)
        {
            var segment = activePlan.Segments[i];
            var start   = segmentWaypointIndices[i];
            for (var waypointIndex = start; waypointIndex < segment.Waypoints.Count; waypointIndex++)
                result.Add(segment.Waypoints[waypointIndex]);
        }

        return result;
    }

    private void ExecuteJump()
    {
        if (condition[ConditionFlag.Diving])
            return;

        if (DateTime.Now >= nextJump)
        {
            gameControl.ExecuteJump();
            nextJump = DateTime.Now.AddMilliseconds(100);
        }
    }

    private void OnNavmeshChanged
    (
        Navmesh?      navmesh,
        RoutePlanner? planner
    ) =>
        Stop();

    private void OnConditionChange
    (
        ConditionFlag flag,
        bool          value
    )
    {
        if (value                            ||
            !RepathConditions.Contains(flag) ||
            activePlan == null)
            return;

        log.Debug("检测到 Condition 变化，重新算路");
        Fail(MovementFailureReason.RepathRequired);
    }

    private bool SuspendsUnstuck() =>
        ReferenceEquals(activeDriver, takeoffDriver) ||
        activePlan         == null                   ||
        activeSegmentIndex >= activePlan.Segments.Count;

    private bool IsAirborne =>
        condition.Any(ConditionFlag.InFlight, ConditionFlag.Diving);
}
