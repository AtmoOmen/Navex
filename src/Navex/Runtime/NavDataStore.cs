using Navex.Core.Data;

namespace Navex.Runtime;

public sealed class NavDataStore
{
    private readonly Lock transitionLock = new();

    private NavData? current;

    public NavData? Current =>
        Volatile.Read(ref current);

    public string CurrentSceneKey =>
        Current?.SceneKey ?? string.Empty;

    public event Action<NavData?>? Changed;

    public void Publish
    (
        NavData data
    )
    {
        NavData? previous;

        lock (transitionLock)
        {
            previous = Interlocked.Exchange(ref current, data);
        }

        Changed?.Invoke(data);
        previous?.Release();
    }

    public void PublishGround
    (
        string         sceneKey,
        GroundNavData  ground,
        LogicalLinkSet links
    ) =>
        Publish(new NavData(sceneKey, ground, null, links));

    public bool TryAttachFlight
    (
        string        sceneKey,
        FlightNavData flight
    )
    {
        NavData?       updated;
        FlightNavData? replacedFlight;

        lock (transitionLock)
        {
            var snapshot = current;

            if (snapshot == null || !string.Equals(snapshot.SceneKey, sceneKey, StringComparison.Ordinal))
            {
                flight.Release();
                return false;
            }

            replacedFlight = snapshot.Flight;
            updated        = snapshot.WithFlight(flight);
            Interlocked.Exchange(ref current, updated);
        }

        Changed?.Invoke(updated);
        replacedFlight?.Release();
        return true;
    }

    public bool TryUpdateLinks
    (
        string         sceneKey,
        LogicalLinkSet links
    )
    {
        NavData? updated;

        lock (transitionLock)
        {
            var snapshot = current;
            if (snapshot == null || !string.Equals(snapshot.SceneKey, sceneKey, StringComparison.Ordinal))
                return false;

            updated = snapshot.WithLinks(links);
            Interlocked.Exchange(ref current, updated);
        }

        Changed?.Invoke(updated);
        return true;
    }

    public void Clear()
    {
        NavData? previous;

        lock (transitionLock)
        {
            previous = Interlocked.Exchange(ref current, null);
        }

        if (previous == null)
            return;

        Changed?.Invoke(null);
        previous.Release();
    }
}
