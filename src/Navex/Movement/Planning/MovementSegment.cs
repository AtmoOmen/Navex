using System.Numerics;
using Navex.Core.Navigation.Enums;
using Navex.Core.Navigation.Ground.Models;

namespace Navex.Movement.Planning;

internal sealed class MovementSegment
{
    public required NavigationSegmentKind    Kind                { get; init; }
    public required NavigationMode           NavigationMode        { get; init; }
    public          Vector3                StartPosition       { get; init; }
    public          float                  CompletionTolerance { get; init; }
    public          IReadOnlyList<Vector3> Waypoints           { get; init; } = [];
    public          GroundCorridorPayload? GroundCorridor      { get; init; }
}
