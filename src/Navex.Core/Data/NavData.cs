namespace Navex.Core.Data;

public sealed class NavData
(
    string         sceneKey,
    GroundNavData? ground,
    FlightNavData? flight,
    LogicalLinkSet links
)
{
    public string SceneKey { get; } = sceneKey;

    public GroundNavData? Ground { get; } = ground;

    public FlightNavData? Flight { get; } = flight;

    public LogicalLinkSet Links { get; } = links;

    public bool HasGround =>
        Ground != null;

    public bool HasFlight =>
        Flight != null;

    public NavData WithGround
    (
        GroundNavData groundData
    ) =>
        new(SceneKey, groundData, Flight, Links);

    public NavData WithFlight
    (
        FlightNavData flightData
    ) =>
        new(SceneKey, Ground, flightData, Links);

    public NavData WithLinks
    (
        LogicalLinkSet linkSet
    ) =>
        new(SceneKey, Ground, Flight, linkSet);

    public void Release()
    {
        Ground?.Release();
        Flight?.Release();
    }
}
