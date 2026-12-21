namespace Navex.Core.Build.Enums;

[Flags]
public enum PrimitiveFlags
{
    None            = 0,
    ForceUnwalkable = 1 << 0,
    FlyThrough      = 1 << 1,
    Unlandable      = 1 << 2,
    ForceWalkable   = 1 << 3,
    VolumeOnly      = 1 << 4,
    Ignore          = 1 << 5,
    SwimSurface     = 1 << 6
}
