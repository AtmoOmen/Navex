namespace Navex.Runtime;

public enum NavigationPlanState
{
    Invalid      = 0,
    Planning     = 1,
    Ready        = 2,
    Moving       = 3,
    Paused       = 4,
    Arrived      = 5,
    Canceled     = 6,
    UserCanceled = 7,
    PlanFailed   = 8,
    StuckAborted = 9
}
