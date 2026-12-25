using Navex.Core.Data;
using Navex.Runtime.Links;

namespace Navex.Runtime;

public sealed class NavDataStore
{
    private readonly Lock transitionLock = new();

    private NavData? current;

    private SceneLinkCatalog currentLinkCatalog = SceneLinkCatalog.Empty;

    private long sessionEpoch;

    public NavData? Current =>
        Volatile.Read(ref current);

    public SceneLinkCatalog CurrentLinkCatalog =>
        Volatile.Read(ref currentLinkCatalog);

    public string CurrentSceneKey =>
        Current?.SceneKey ?? string.Empty;

    public long SessionEpoch =>
        Volatile.Read(ref sessionEpoch);

    public event Action<NavData?>? Changed;

    public event Action<long>? SessionInvalidated;

    public void Publish
    (
        NavData           data,
        SceneLinkCatalog? linkCatalog = null
    )
    {
        long epoch;

        lock (transitionLock)
        {
            Interlocked.Exchange(ref current,            data);
            Interlocked.Exchange(ref currentLinkCatalog, linkCatalog ?? SceneLinkCatalog.Empty);
            epoch = Interlocked.Increment(ref sessionEpoch);
        }

        SessionInvalidated?.Invoke(epoch);
        Changed?.Invoke(data);
    }

    public void PublishGround
    (
        string           sceneKey,
        GroundNavData    ground,
        SceneLinkCatalog linkCatalog
    ) =>
        Publish(new NavData(sceneKey, ground, null, linkCatalog.AllLinks), linkCatalog);

    public bool TryAttachFlight
    (
        string        sceneKey,
        FlightNavData flight
    )
    {
        NavData? updated;

        lock (transitionLock)
        {
            var snapshot = current;

            if (snapshot == null || !string.Equals(snapshot.SceneKey, sceneKey, StringComparison.Ordinal))
                return false;

            updated = snapshot.WithFlight(flight);
            Interlocked.Exchange(ref current, updated);
        }

        Changed?.Invoke(updated);
        return true;
    }

    public bool TryUpdateLinks
    (
        string           sceneKey,
        SceneLinkCatalog linkCatalog
    )
    {
        NavData? updated;

        lock (transitionLock)
        {
            var snapshot = current;
            if (snapshot == null || !string.Equals(snapshot.SceneKey, sceneKey, StringComparison.Ordinal))
                return false;

            updated = snapshot.WithLinks(linkCatalog.AllLinks);
            Interlocked.Exchange(ref current,            updated);
            Interlocked.Exchange(ref currentLinkCatalog, linkCatalog);
        }

        Changed?.Invoke(updated);
        return true;
    }

    public void Clear()
    {
        NavData? previous;
        long     epoch;

        lock (transitionLock)
        {
            previous = Interlocked.Exchange(ref current, null);
            Interlocked.Exchange(ref currentLinkCatalog, SceneLinkCatalog.Empty);
            epoch = Interlocked.Increment(ref sessionEpoch);
        }

        SessionInvalidated?.Invoke(epoch);

        if (previous == null)
            return;

        Changed?.Invoke(null);
    }
}
