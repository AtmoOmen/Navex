using System.Diagnostics;
using System.Text;
using Dalamud.Plugin.Services;
using Navex.Core.Build;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Game;
using Navex.Game.Scene;
using Navex.Hosting;
using Navex.Navigation.Ground;

namespace Navex.Navigation;

public sealed class NavmeshLoadPipeline
(
    PluginConfigStore           configStore,
    GameLayoutService           layoutService,
    GameWorldState              worldState,
    NavmeshCacheStore           cacheStore,
    ExternalNavmeshBuildClient  externalBuildClient,
    INavmeshCustomizationSource customizationSource,
    ActiveNavmeshState          navmeshState,
    PathfindingCoordinator      pathfindingCoordinator,
    FloodFill                   floodFill,
    IFramework                  framework,
    IDataManager                dataManager,
    IPluginLog                  log
)
    : IDisposable
{
    private float                    loadTaskProgress = -1f;
    private CancellationTokenSource? currentCancelSource;
    private Task                     loadTask = Task.CompletedTask;

    public float LoadTaskProgress => Volatile.Read(ref loadTaskProgress);

    public float ExternalBuildProgress
    {
        get => Volatile.Read(ref field);
        internal set => Volatile.Write(ref field, value);
    } = -1f;

    public void Dispose()
    {
        pathfindingCoordinator.CancelAll();
        ClearState();
    }

    public void Update()
    {
        var currentKey = layoutService.GetCurrentLayoutKey();
        if (currentKey == navmeshState.CurrentKey)
            return;

        if (!configStore.Current.AutoLoadNavmesh)
        {
            if (navmeshState.CurrentKey.Length == 0)
                return;

            currentKey = string.Empty;
        }

        Log($"场景转换。当前: '{navmeshState.CurrentKey}' 目标: '{currentKey}'");
        navmeshState.CurrentKey = currentKey;
        Reload(true);
    }

    public bool Reload
    (
        bool allowLoadFromCache
    )
    {
        ClearState();

        if (navmeshState.CurrentKey.Length <= 0)
            return true;

        var cts = currentCancelSource = new();
        ExecuteWhenIdle
        (
            async cancel =>
            {
                Volatile.Write(ref loadTaskProgress, 0f);

                try
                {
                    var cutsceneStart = Stopwatch.GetTimestamp();

                    while (worldState.IsInCutscene)
                    {
                        if (Stopwatch.GetElapsedTime(cutsceneStart).TotalSeconds >= 5)
                        {
                            cutsceneStart = Stopwatch.GetTimestamp();
                            Log("等待过场剧情结束");
                        }

                        await Task.Delay(100, cancel);
                    }

                    while (!worldState.IsTerritoryFullyLoaded)
                        await Task.Delay(100, cancel);

                    var snapshotStart = Stopwatch.GetTimestamp();
                    var (cacheKey, scene) = await framework.Run
                                            (
                                                () =>
                                                {
                                                    var captured = layoutService.CaptureActiveScene();
                                                    return (layoutService.GetCacheKey(captured), captured);
                                                },
                                                cancel
                                            );
                    Log($"场景快照耗时: {Stopwatch.GetElapsedTime(snapshotStart).TotalMilliseconds:f1} 毫秒");
                    Log($"开始构建。键: {cacheKey} 允许重载: {allowLoadFromCache}");

                    var (navmesh, cacheFile) = await Task.Run
                                               (
                                                   async () =>
                                                   {
                                                       var result = await BuildNavmeshAsync(scene, cacheKey, allowLoadFromCache, cancel);
                                                       cancel.ThrowIfCancellationRequested();
                                                       return result;
                                                   },
                                                   cancel
                                               );

                    Log($"加载完毕。键: {cacheKey}");
                    await floodFill.EnsureLoadedAsync();

                    if (floodFill.TryLookup(scene.TerritoryID, out var points))
                    {
                        var pruneSeeds = points.ToArray();
                        Log($"已禁用不可达裁剪，跳过 {pruneSeeds.Length} 个种子点");
                    }

                    navmeshState.SetActive(navmesh);

                    if (cacheFile != null)
                        cacheStore.QueueWrite(cacheKey, cacheFile, navmesh);
                }
                finally
                {
                    Volatile.Write(ref loadTaskProgress, -1f);
                }
            },
            cts.Token
        );

        return true;
    }

    public void ClearForSceneChange()
    {
        navmeshState.CurrentKey = string.Empty;
        ClearState();
    }

    public async Task<Navmesh> BuildExternalNavmeshAsync
    (
        string            cacheKey,
        BuildScene        scene,
        NavmeshSettings   settings,
        int               customizationVersion,
        string            buildSignature,
        Action<double>?   onProgress,
        CancellationToken cancel
    )
    {
        var rawFile = await externalBuildClient.RunBuildAsync(cacheKey, scene, settings, onProgress, cancel);

        try
        {
            await using var rawStream = new FileStream(rawFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var       rawReader = new BinaryReader(rawStream, Encoding.UTF8, true);
            var (loaded, _, _) = Navmesh.Deserialize(rawReader, customizationVersion, buildSignature, cancel);
            return loaded;
        }
        finally
        {
            try
            {
                if (rawFile.Exists)
                    rawFile.Delete();
            }
            catch
            {
                // ignored
            }
        }
    }

    public Task<FileInfo> RunExternalBuildAsync
    (
        string            cacheKey,
        BuildScene        scene,
        NavmeshSettings   settings,
        Action<double>?   onProgress,
        CancellationToken cancel
    ) =>
        externalBuildClient.RunBuildAsync(cacheKey, scene, settings, onProgress, cancel);

    public async Task<BuildScene> ExtractBuildSceneAsync
    (
        SceneDefinition      scene,
        NavmeshCustomization customization,
        CancellationToken    cancel
    )
    {
        var extractStart = Stopwatch.GetTimestamp();
        var extractor    = new SceneExtractor(scene, dataManager);
        customization.CustomizeScene(extractor);
        cancel.ThrowIfCancellationRequested();
        Log($"场景几何提取耗时: {Stopwatch.GetElapsedTime(extractStart).TotalMilliseconds:f1} 毫秒");
        return await Task.FromResult<BuildScene>(extractor);
    }

    public static NavmeshSettings PrepareBuildSettings
    (
        SceneDefinition      scene,
        NavmeshCustomization customization
    )
    {
        var settings = customization.GetBuildSettings(scene);
        settings.Flyable              = customization.IsFlyingSupported(scene);
        settings.CustomizationVersion = customization.Version;

        var offMeshBuilder = new OffMeshConnectionBuilder();
        customization.CustomizeOffMeshConnections(offMeshBuilder);
        settings.OffMeshConnections = offMeshBuilder.Build();
        return settings;
    }

    private async Task<(Navmesh Navmesh, FileInfo? CacheFile)> BuildNavmeshAsync
    (
        SceneDefinition   scene,
        string            cacheKey,
        bool              allowLoadFromCache,
        CancellationToken cancel
    )
    {
        var totalStart = Stopwatch.GetTimestamp();
        Log($"构建任务开始。键: {cacheKey}");
        var customization  = customizationSource.ResolveForScene(scene);
        var settings       = PrepareBuildSettings(scene, customization);
        var buildSignature = settings.BuildSignature();
        var cache          = cacheStore.GetCacheFile(cacheKey);
        var layers         = scene.FestivalLayers.ToList();

        if (allowLoadFromCache                                                                                                       &&
            cacheStore.TryLoad(cache, cacheKey, customization, settings, buildSignature, layers, totalStart, cancel, out var cached) &&
            cached != null)
            return (cached, null);

        var buildScene = await ExtractBuildSceneAsync(scene, customization, cancel);
        cancel.ThrowIfCancellationRequested();

        var buildStart = Stopwatch.GetTimestamp();
        var rawFile = await externalBuildClient.RunBuildAsync
                      (
                          cacheKey,
                          buildScene,
                          settings,
                          progress => Volatile.Write(ref loadTaskProgress, Math.Clamp((float)progress, 0f, 0.99f)),
                          cancel
                      );
        Volatile.Write(ref loadTaskProgress, 0.99f);
        Log($"外置冷构建耗时: {Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds:f1} 毫秒");

        Navmesh runtimeMesh;

        await using (var rawStream = new FileStream(rawFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
        using (var rawReader = new BinaryReader(rawStream, Encoding.UTF8, true))
        {
            var (loaded, _, _) = Navmesh.Deserialize(rawReader, customization.Version, buildSignature, cancel);
            loaded.RegisterBuildTimeOffMeshConnections(settings.OffMeshConnections);
            customization.CustomizeMesh(loaded, layers);
            runtimeMesh = loaded;
        }

        var cacheWriteStart = Stopwatch.GetTimestamp();
        cacheStore.MoveRawBuildToCache(cacheKey, rawFile, cache);
        Log($"缓存写入耗时: {Stopwatch.GetElapsedTime(cacheWriteStart).TotalMilliseconds:f1} 毫秒");

        if (cacheStore.RecordAccess(cache))
            cacheStore.RemoveExpired();

        Log($"总构建耗时: {Stopwatch.GetElapsedTime(totalStart).TotalMilliseconds:f1} 毫秒");
        Volatile.Write(ref loadTaskProgress, 1f);
        return (runtimeMesh, null);
    }

    private void ClearState()
    {
        if (currentCancelSource != null)
        {
            currentCancelSource.Cancel();
            currentCancelSource.Dispose();
            currentCancelSource = null;
        }

        pathfindingCoordinator.CancelAll();
        navmeshState.Clear();
    }

    private void ExecuteWhenIdle
    (
        Func<CancellationToken, Task> task,
        CancellationToken             token
    )
    {
        var previous = loadTask;
        loadTask = framework.Run
        (
            async () =>
            {
                try
                {
                    await previous;
                }
                catch
                {
                    // ignored
                }

                if (token.IsCancellationRequested)
                    return;

                try
                {
                    await task(token);
                }
                catch (OperationCanceledException)
                {
                    Log("加载任务已取消");
                }
                catch (Exception ex)
                {
                    log.Error(ex, "[NavmeshLoadPipeline] 加载任务失败");
                }
            },
            token
        );
    }

    private void Log
    (
        string message
    ) =>
        log.Debug($"[NavmeshLoadPipeline] [{Environment.CurrentManagedThreadId}] {message}");
}
