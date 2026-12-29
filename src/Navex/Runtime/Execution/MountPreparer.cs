using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using Navex.Core.Plan;
using Navex.Game;

namespace Navex.Runtime.Execution;

internal sealed class MountPreparer
(
    GameControlService gameControl,
    IPluginLog         log
)
{
    private long startTimestamp;

    private bool hasIssuedAction;

    public bool IsActive { get; private set; }

    public void Reset()
    {
        IsActive        = false;
        startTimestamp  = 0L;
        hasIssuedAction = false;
    }

    public bool TryBegin
    (
        NavigationPath path,
        Vector3        currentPos,
        uint           preferredMountID
    )
    {
        Reset();

        if (gameControl.IsMounted() ||
            gameControl.IsDiving()  ||
            gameControl.IsInCombat())
            return false;

        const float MIN_DIST_SQ = ExecutionTuning.MIN_GROUND_MOUNT_DISTANCE * ExecutionTuning.MIN_GROUND_MOUNT_DISTANCE;

        if (!RequiresFlight(path) &&
            Vector3.DistanceSquared(currentPos, path.FinalDestination) < MIN_DIST_SQ)
            return false;

        if (!gameControl.IsMountActionAvailable(preferredMountID))
            return false;

        IsActive       = true;
        startTimestamp = Stopwatch.GetTimestamp();
        return true;
    }

    public bool Update
    (
        uint preferredMountID
    )
    {
        if (!IsActive)
            return false;

        if (gameControl.IsMounted()  ||
            gameControl.IsInCombat() ||
            gameControl.IsDiving())
        {
            Reset();
            return false;
        }

        var now = Stopwatch.GetTimestamp();

        if (Stopwatch.GetElapsedTime(startTimestamp, now).TotalSeconds >= ExecutionTuning.ACTION_TIMEOUT_SECONDS)
        {
            log.Debug("[MountPreparer] 自动召唤坐骑超时，继续执行后续移动");
            Reset();
            return false;
        }

        if (gameControl.IsCasting() ||
            hasIssuedAction)
        {
            gameControl.ResetAFKTime();
            return true;
        }

        if (gameControl.GetCurrentMoveSpeed() > 0f)
        {
            gameControl.ResetAFKTime();
            return true;
        }

        if (!gameControl.TrySummonMount(preferredMountID))
        {
            Reset();
            return false;
        }

        hasIssuedAction = true;
        gameControl.ResetAFKTime();
        return true;
    }

    private static bool RequiresFlight
    (
        NavigationPath path
    )
    {
        foreach (var step in path.Steps)
        {
            if (step.Action is NavigationActionKind.Takeoff or NavigationActionKind.Fly or NavigationActionKind.Land)
                return true;
        }

        return false;
    }
}
