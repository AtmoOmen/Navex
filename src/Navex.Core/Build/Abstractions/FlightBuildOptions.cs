using System.Globalization;
using Navex.Core.World;

namespace Navex.Core.Build.Abstractions;

public sealed record FlightBuildOptions
{
    public int CustomizationVersion { get; init; }

    public static string ComputeBuildSignature() =>
        string.Create
        (
            CultureInfo.InvariantCulture,
            $"v=5;r={WorldCharacterPhysics.FLIGHT_CAPSULE_RADIUS:F2};gc={WorldCharacterPhysics.FLIGHT_GROUND_CLEARANCE:F2};hc={WorldCharacterPhysics.FLIGHT_HEAD_CLEARANCE:F2};"
        );
}
