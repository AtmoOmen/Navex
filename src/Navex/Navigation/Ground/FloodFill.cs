using System.Numerics;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Navex.Hosting;
using Seeds = System.Collections.Generic.Dictionary<uint, System.Collections.Generic.List<Navex.Navigation.Ground.JsonVec>>;

namespace Navex.Navigation.Ground;

public sealed class FloodFill
{
    public const string REMOTE_SOURCE = "https://raw.githubusercontent.com/awgil/ffxiv_navmesh/refs/heads/seeds/seeds.json";

    private static readonly JsonSerializerOptions DeOpts = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private static readonly JsonSerializerOptions SerOpts = new()
    {
        WriteIndented = true,
        IndentSize    = 2
    };

    private static readonly HttpClient Client = new();

    private readonly IPluginLog    log;
    private readonly string        localSource;
    private readonly SemaphoreSlim initGate = new(1, 1);

    private Seeds? seedsRemote;
    private Seeds? seedsLocal;

    public event Action<uint, Vector3>? PointAdded;

    public FloodFill
    (
        PluginPaths paths,
        IPluginLog  log
    )
    {
        this.log    = log;
        localSource = Path.Join(paths.ConfigDirectory.FullName, "seeds-local.json");
    }

    public bool IsLoaded => seedsRemote != null &&
                            seedsLocal  != null;

    public void Clear()
    {
        seedsRemote = null;
        seedsLocal  = null;
    }

    public async Task EnsureLoadedAsync()
    {
        if (IsLoaded)
            return;

        await initGate.WaitAsync();

        try
        {
            if (IsLoaded)
                return;

            await LoadCoreAsync();
        }
        finally
        {
            initGate.Release();
        }
    }

    public void AddPoint
    (
        uint    zone,
        Vector3 point
    )
    {
        seedsLocal ??= [];
        seedsLocal.TryAdd(zone, []);
        seedsLocal[zone].Add(point);
        PointAdded?.Invoke(zone, point);
    }

    public async Task SerializeAsync()
    {
        var fileInfo = new FileInfo(localSource);
        fileInfo.Directory?.Create();
        await using var stream = fileInfo.Create();
        await JsonSerializer.SerializeAsync(stream, new SortedDictionary<uint, List<JsonVec>>(seedsLocal ?? []), SerOpts);
    }

    public bool TryLookup
    (
        uint                     territoryType,
        out IEnumerable<Vector3> points
    )
    {
        var collA = seedsRemote != null &&
                    seedsRemote.TryGetValue(territoryType, out var remote) ?
                        remote :
                        [];
        var collB = seedsLocal != null &&
                    seedsLocal.TryGetValue(territoryType, out var local) ?
                        local :
                        [];

        points = [.. collA, .. collB];
        return collA.Count > 0 ||
               collB.Count > 0;
    }

    private async Task LoadCoreAsync()
    {
        Seeds remote = [];
        Seeds local  = [];

        try
        {
            using var response = await Client.GetAsync(REMOTE_SOURCE);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync();
            remote = await FromStreamAsync(body);
        }
        catch (HttpRequestException ex)
        {
            log.Warning(ex, "Unable to fetch seeds from Github, quality will be lacking");
        }

        try
        {
            var             fileInfo = new FileInfo(localSource);
            await using var stream   = fileInfo.OpenRead();
            local = await FromStreamAsync(stream);
        }
        catch (FileNotFoundException ex)
        {
            log.Info(ex, "Local seeds file not found");
        }

        foreach (var (zone, remoteList) in remote)
        {
            if (local.TryGetValue(zone, out var localList))
                localList.RemoveAll(l => remoteList.Any(r => Vector3.DistanceSquared(r, l) < 10));
        }

        seedsRemote = remote;
        seedsLocal  = local;
    }

    private async Task<Seeds> FromStreamAsync
    (
        Stream stream
    )
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<Seeds>(stream, DeOpts) ?? [];
        }
        catch (JsonException ex)
        {
            log.Warning(ex, "Unable to load flood points");
            return [];
        }
    }
}
