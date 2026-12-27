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

    private long actionIssuedTimestamp;

    private long castEndedTimestamp;

    private bool hasIssuedAction;

    private bool castObserved;

    public bool IsActive { get; private set; }

    public void Reset()
    {
        IsActive              = false;
        startTimestamp        = 0L;
        actionIssuedTimestamp = 0L;
        castEndedTimestamp    = 0L;
        hasIssuedAction       = false;
        castObserved          = false;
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

        if (!RequiresFlight(path) &&
            Vector3.DistanceSquared(currentPos, path.FinalDestination) < MIN_GROUND_MOUNT_DISTANCE_SQ)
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

        if (gameControl.IsMounted())
        {
            Reset();
            return false;
        }

        if (gameControl.IsInCombat() ||
            gameControl.IsDiving())
        {
            Reset();
            return false;
        }

        var now = Stopwatch.GetTimestamp();

        if (Stopwatch.GetElapsedTime(startTimestamp, now).TotalSeconds >= MOUNT_TIMEOUT_SECONDS)
        {
            log.Debug("[MountPreparer] 自动召唤坐骑超时，继续执行后续移动");
            Reset();
            return false;
        }

        if (gameControl.IsCasting())
        {
            castObserved       = true;
            castEndedTimestamp = 0L;
            gameControl.ResetAFKTime();
            return true;
        }

        if (castObserved)
        {
            if (castEndedTimestamp == 0L)
            {
                castEndedTimestamp = now;
                gameControl.ResetAFKTime();
                return true;
            }

            if (Stopwatch.GetElapsedTime(castEndedTimestamp, now).TotalSeconds < POST_CAST_GRACE_SECONDS)
            {
                gameControl.ResetAFKTime();
                return true;
            }

            log.Debug("[MountPreparer] 坐骑咏唱结束但未进入骑乘状态，放弃等待");
            Reset();
            return false;
        }

        if (hasIssuedAction)
        {
            if (Stopwatch.GetElapsedTime(actionIssuedTimestamp, now).TotalSeconds < ACTION_ACK_TIMEOUT_SECONDS)
            {
                gameControl.ResetAFKTime();
                return true;
            }

            log.Debug("[MountPreparer] 坐骑动作未生效，放弃等待");
            Reset();
            return false;
        }

        if (gameControl.GetCurrentMoveSpeed() > MAX_MOUNT_CAST_SPEED)
        {
            gameControl.ResetAFKTime();
            return true;
        }

        if (!gameControl.TrySummonMount(preferredMountID))
        {
            Reset();
            return false;
        }

        hasIssuedAction       = true;
        actionIssuedTimestamp = now;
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

    #region 常量

    private const float MIN_GROUND_MOUNT_DISTANCE_SQ = 12f * 12f;

    private const float MAX_MOUNT_CAST_SPEED = 0.1f;

    private const double MOUNT_TIMEOUT_SECONDS = 5.0;

    private const double ACTION_ACK_TIMEOUT_SECONDS = 1.0;

    private const double POST_CAST_GRACE_SECONDS = 0.4;

    #endregion
}
