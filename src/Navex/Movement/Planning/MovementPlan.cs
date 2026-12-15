using System.Numerics;
using Navex.Core.Navigation.Enums;

namespace Navex.Movement.Planning;

internal sealed class MovementPlan
{
    public required NavigationMode          RequestedMode        { get; init; }
    public required Vector3               RequestedDestination { get; init; }
    public required Vector3               FinalDestination     { get; init; }
    public required float                 DestinationTolerance { get; init; }
    public          List<MovementSegment> Segments             { get; init; } = [];
}
