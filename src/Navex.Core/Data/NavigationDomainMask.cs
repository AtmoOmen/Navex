namespace Navex.Core.Data;

[Flags]
public enum NavigationDomainMask
{
    None = 0,

    Ground = 1 << 0,

    Flight = 1 << 1,

    All = Ground | Flight
}
