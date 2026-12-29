using System.Diagnostics;
using Dalamud.Plugin.Services;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Models;
using Navex.Core.Build.Worker;
using Navex.Core.Data;
using Navex.Core.Data.Ground;
using Navex.Customization.Abstractions;
using Navex.Game;
using Navex.Game.Scene;
using Navex.Hosting;
using Navex.Runtime.Links;

namespace Navex.Runtime;

public sealed class NavDataLoader
(
    PluginConfigStore           configStore,
    GameLayoutService           layoutService,
    GameWorldState              worldState,
    NavDataStore                dataStore,
    NavCacheStore               cacheStore,
    WorkerBuildClient           workerClient,
    NavigationService           navigationService,
    INavmeshCustomizationSource customizationSource,
    IFramework                  framework,
    IDataManager                dataManager,
    IPluginLog                  log
) : IDisposable
{
    private readonly record struct CapturedScene
    (
        string          CacheKey,
        string          ShardKey,
        SceneDefinition Scene
    );

    private readonly Lock stateLock = new();

    private CancellationTokenSource? loadCancelSource;

    private long loadGeneration;

    private float groundProgress = -1f;

    private float flightProgress = -1f;

    private bool isFlightSupported;

    private GroundBuildDiagnostics? groundBuildDiagnostics;

    private int groundPlannedTileCount = -1;

    private int groundCacheHitTileCount = -1;

    private int groundTilesToBuildCount = -1;

    private double groundCacheReadMs = -1d;

    private double groundSceneCaptureMs = -1d;

    private double groundSceneExtractMs = -1d;

    private double groundSceneTilePlanMs = -1d;

    private double groundDiveLayerMs = -1d;

    private double groundMissingTileLookupMs = -1d;

    private double groundCommitAndReadMs = -1d;

    public float GroundLoadProgress =>
        Volatile.Read(ref groundProgress);

    public float FlightLoadProgress =>
        Volatile.Read(ref flightProgress);

    public GroundBuildDiagnostics? LatestGroundBuildDiagnostics =>
        Volatile.Read(ref groundBuildDiagnostics);

    public int GroundPlannedTileCount =>
        Volatile.Read(ref groundPlannedTileCount);

    public int GroundCacheHitTileCount =>
        Volatile.Read(ref groundCacheHitTileCount);

    public int GroundTilesToBuildCount =>
        Volatile.Read(ref groundTilesToBuildCount);

    public double GroundCacheReadMs =>
        Volatile.Read(ref groundCacheReadMs);

    public double GroundSceneCaptureMs =>
        Volatile.Read(ref groundSceneCaptureMs);

    public double GroundSceneExtractMs =>
        Volatile.Read(ref groundSceneExtractMs);

    public double GroundSceneTilePlanMs =>
        Volatile.Read(ref groundSceneTilePlanMs);

    public double GroundDiveLayerMs =>
        Volatile.Read(ref groundDiveLayerMs);

    public double GroundMissingTileLookupMs =>
        Volatile.Read(ref groundMissingTileLookupMs);

    public double GroundCommitAndReadMs =>
        Volatile.Read(ref groundCommitAndReadMs);

    public bool IsReady =>
        IsGroundReady &&
        (!Volatile.Read(ref isFlightSupported) ||
         IsFlightReady);

    public bool IsGroundReady =>
        dataStore.Current?.HasGround == true;

    public bool IsFlightReady =>
        dataStore.Current?.HasFlight == true;

    public bool IsFlightSupported =>
        Volatile.Read(ref isFlightSupported);

    public bool IsBuilding =>
        GroundLoadProgress >= 0f ||
        FlightLoadProgress >= 0f;

    public string ActiveLayoutKey { get; private set; } = string.Empty;

    public void Dispose() =>
        CancelAndClear();

    public void ClearForSceneChange()
    {
        ActiveLayoutKey = string.Empty;
        CancelAndClear();
    }

    public void Update()
    {
        var currentKey = layoutService.GetCurrentLayoutKey();

        if (string.Equals(currentKey, ActiveLayoutKey, StringComparison.Ordinal))
            return;

        if (!configStore.Current.AutoLoadNavmesh)
        {
            if (ActiveLayoutKey.Length == 0)
                return;

            currentKey = string.Empty;
        }

        ActiveLayoutKey = currentKey;
        Reload(true);
    }

    public bool Reload
    (
        bool allowCache
    )
    {
        CancelAndClear();

        if (ActiveLayoutKey.Length == 0)
            return false;

        var  cts = new CancellationTokenSource();
        long generation;

        lock (stateLock)
        {
            loadCancelSource = cts;
            generation       = Interlocked.Increment(ref loadGeneration);
        }

        _ = Task.Run(() => RunTwoStageLoadAsync(allowCache, generation, cts.Token), cts.Token);
        return true;
    }

    private async Task RunTwoStageLoadAsync
    (
        bool              allowCache,
        long              generation,
        CancellationToken cancel
    )
    {
        SetGroundProgress(generation, 0f);
        SetFlightProgress(generation, -1f);

        try
        {
            var totalStart   = Stopwatch.GetTimestamp();
            var captureStart = Stopwatch.GetTimestamp();

            var (cacheKey, shardKey, sceneMeta) = await framework.Run
                                                  (
                                                      () =>
                                                      {
                                                          var captured = layoutService.CaptureActiveSceneMetadata();
                                                          return new CapturedScene
                                                              (layoutService.GetCacheKey(captured), layoutService.GetShardKey(captured), captured);
                                                      },
                                                      cancel
                                                  );

            var captureMs = Stopwatch.GetElapsedTime(captureStart).TotalMilliseconds;

            var customization   = customizationSource.ResolveForScene(sceneMeta);
            var groundOptions   = CreateGroundOptions(sceneMeta, customization);
            var groundSig       = groundOptions.ComputeBuildSignature();
            var linkCatalog     = SceneLinkAssembler.BuildCatalog(sceneMeta, customization);
            var flightSupported = customization.IsFlyingSupported(sceneMeta);

            var flightOptions = flightSupported ?
                                    new FlightBuildOptions
                                    {
                                        SceneVersion         = SceneDefinition.SCENE_VERSION,
                                        CustomizationVersion = customization.Version
                                    } :
                                    null;
            var flightSig = flightSupported ?
                                FlightBuildOptions.ComputeBuildSignature() :
                                null;
            var flightFile = flightSupported ?
                                 cacheStore.GetFlightCacheFile(cacheKey) :
                                 null;

            var groundStart = Stopwatch.GetTimestamp();
            var groundResult = allowCache ?
                                   cacheStore.TryReadGround(cacheKey, groundOptions.SceneVersion, groundOptions.CustomizationVersion, groundSig, cancel) :
                                   null;
            var groundReadMs = Stopwatch.GetElapsedTime(groundStart).TotalMilliseconds;
            Volatile.Write(ref groundCacheReadMs, groundReadMs);

            SceneDefinition?                   fullScene       = null;
            SceneExtractor?                    extractedScene  = null;
            Dictionary<MeshPart, ContentHash>? partHashCache   = null;
            ContentHash?                       flightSceneHash = null;

            if (groundResult == null)
            {
                await WaitTerritoryReadyAsync(cancel);

                var sceneCaptureStart = Stopwatch.GetTimestamp();
                fullScene = await framework.Run(layoutService.CaptureActiveScene, cancel);
                Volatile.Write(ref groundSceneCaptureMs, Stopwatch.GetElapsedTime(sceneCaptureStart).TotalMilliseconds);

                var sceneExtractStart = Stopwatch.GetTimestamp();
                extractedScene = ExtractBuildScene(fullScene, customization, cancel);
                Volatile.Write(ref groundSceneExtractMs, Stopwatch.GetElapsedTime(sceneExtractStart).TotalMilliseconds);

                var tilePlanStart = Stopwatch.GetTimestamp();
                partHashCache = new(ReferenceEqualityComparer.Instance);
                var tilePlan = GroundTileBucketer.CreatePlan(extractedScene, groundOptions, partHashCache);
                Volatile.Write(ref groundSceneTilePlanMs, Stopwatch.GetElapsedTime(tilePlanStart).TotalMilliseconds);

                var diveLayerStart = Stopwatch.GetTimestamp();
                var diveLayer      = DiveLayerBuilder.Build(extractedScene, cancel);
                Volatile.Write(ref groundDiveLayerMs, Stopwatch.GetElapsedTime(diveLayerStart).TotalMilliseconds);

                var cacheLookupStart = Stopwatch.GetTimestamp();
                var missingBuckets = allowCache ?
                                         cacheStore.FindMissingTiles(shardKey, tilePlan.Tiles) :
                                         [.. tilePlan.Tiles];
                Volatile.Write(ref groundMissingTileLookupMs, Stopwatch.GetElapsedTime(cacheLookupStart).TotalMilliseconds);
                Volatile.Write(ref groundPlannedTileCount,    tilePlan.Tiles.Count);
                Volatile.Write(ref groundCacheHitTileCount,   tilePlan.Tiles.Count - missingBuckets.Count);
                Volatile.Write(ref groundTilesToBuildCount,   missingBuckets.Count);

                if (missingBuckets.Count == 0)
                {
                    var commitStart = Stopwatch.GetTimestamp();
                    cacheStore.SaveGroundManifest(cacheKey, shardKey, groundOptions, tilePlan.Tiles, diveLayer);
                    groundResult = cacheStore.TryReadGround(cacheKey, groundOptions.SceneVersion, groundOptions.CustomizationVersion, groundSig, cancel) ??
                                   throw new InvalidOperationException("地面清单写入后读取失败");
                    Volatile.Write(ref groundCommitAndReadMs, Stopwatch.GetElapsedTime(commitStart).TotalMilliseconds);
                    log.Debug($"[NavDataLoader] 地面瓦片全部命中缓存，跳过构建: {cacheKey}");
                }
                else
                {
                    var tileTargets = new WorkerGroundTileTarget[missingBuckets.Count];

                    for (var i = 0; i < missingBuckets.Count; ++i)
                    {
                        var bucket = missingBuckets[i];
                        tileTargets[i] = new(bucket.TileIndex, bucket.Hash);
                    }

                    log.Debug($"[NavDataLoader] 地面瓦片命中 {tilePlan.Tiles.Count - missingBuckets.Count}/{tilePlan.Tiles.Count}，待构建 {missingBuckets.Count}: {cacheKey}");

                    var overwriteExisting = !allowCache;
                    var hasValidFlight = flightSupported &&
                                         allowCache      &&
                                         cacheStore.IsFlightCacheValid(flightFile!, flightOptions!.SceneVersion, flightOptions.CustomizationVersion, flightSig!);

                    if (flightSupported &&
                        allowCache      &&
                        !hasValidFlight)
                    {
                        hasValidFlight = TryReuseFlightCacheBySceneHash
                        (
                            cacheKey,
                            flightFile!,
                            extractedScene,
                            flightOptions!,
                            flightSig!,
                            partHashCache,
                            ref flightSceneHash
                        );
                    }

                    if (flightSupported &&
                        !hasValidFlight)
                    {
                        flightSceneHash ??= SceneGeometryHasher.ComputeFlightSceneHash(extractedScene, partHashCache);
                        var buildFlightOptions = flightOptions! with
                        {
                            SceneHash = flightSceneHash
                        };
                        var builtFlightFile = await workerClient.BuildAllAsync
                                              (
                                                  cacheKey,
                                                  extractedScene,
                                                  groundOptions,
                                                  buildFlightOptions,
                                                  tileTargets,
                                                  p => SetGroundProgress(generation, (float)p),
                                                  builtDeltaFile =>
                                                  {
                                                      cancel.ThrowIfCancellationRequested();
                                                      var commitStart = Stopwatch.GetTimestamp();
                                                      var builtGround = CommitAndReadGround
                                                      (
                                                          shardKey,
                                                          cacheKey,
                                                          groundOptions,
                                                          tilePlan.Tiles,
                                                          diveLayer,
                                                          builtDeltaFile,
                                                          overwriteExisting,
                                                          groundSig,
                                                          cancel
                                                      );
                                                      Volatile.Write(ref groundCommitAndReadMs, Stopwatch.GetElapsedTime(commitStart).TotalMilliseconds);
                                                      PublishGround(generation, cacheKey, builtGround, linkCatalog, true);
                                                      SetFlightProgress(generation, 0f);
                                                  },
                                                  p => SetFlightProgress(generation, (float)p),
                                                  diagnostics => SetGroundDiagnostics(generation, diagnostics),
                                                  cancel
                                              );

                        CommitAndAttachFlight(generation, cacheKey, builtFlightFile, flightFile!, buildFlightOptions, flightSig!, cancel);
                        return;
                    }

                    var subsetScene = GroundTileBucketer.ExtractSubsetScene(extractedScene, missingBuckets);
                    var builtFile = await workerClient.BuildGroundAsync
                                    (
                                        cacheKey,
                                        subsetScene,
                                        groundOptions,
                                        tileTargets,
                                        p => SetGroundProgress(generation, (float)p),
                                        diagnostics => SetGroundDiagnostics(generation, diagnostics),
                                        cancel
                                    );
                    var commitStart = Stopwatch.GetTimestamp();
                    var committedGround = CommitAndReadGround
                    (
                        shardKey,
                        cacheKey,
                        groundOptions,
                        tilePlan.Tiles,
                        diveLayer,
                        builtFile,
                        overwriteExisting,
                        groundSig,
                        cancel
                    );
                    Volatile.Write(ref groundCommitAndReadMs, Stopwatch.GetElapsedTime(commitStart).TotalMilliseconds);
                    cancel.ThrowIfCancellationRequested();
                    PublishGround(generation, cacheKey, committedGround, linkCatalog, flightSupported);
                    goto LoadFlight;
                }
            }

            var waitStart = Stopwatch.GetTimestamp();
            await WaitTerritoryReadyAsync(cancel);
            var waitMs  = Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds;
            var totalMs = Stopwatch.GetElapsedTime(totalStart).TotalMilliseconds;

            cancel.ThrowIfCancellationRequested();
            PublishGround
            (
                generation,
                cacheKey,
                groundResult.Data,
                linkCatalog,
                flightSupported,
                $"capture={captureMs:F1}ms, ground={groundReadMs:F1}ms, wait={waitMs:F1}ms, total={totalMs:F1}ms"
            );

            LoadFlight:

            if (!flightSupported)
            {
                log.Debug($"[NavDataLoader] 当前区域不支持飞行，跳过飞行导航构建: {cacheKey}, IntendedUse={sceneMeta.TerritoryIntendedUse}");
                return;
            }

            SetFlightProgress(generation, 0f);

            var flightStart = Stopwatch.GetTimestamp();
            var flightResult = allowCache ?
                                   cacheStore.TryReadFlight(flightFile!, flightOptions!.SceneVersion, flightOptions.CustomizationVersion, flightSig!, cancel) :
                                   null;
            var flightReadMs = Stopwatch.GetElapsedTime(flightStart).TotalMilliseconds;

            if (flightResult == null)
            {
                if (extractedScene == null)
                {
                    fullScene      ??= await framework.Run(layoutService.CaptureActiveScene, cancel);
                    extractedScene =   ExtractBuildScene(fullScene, customization, cancel);
                }

                if (allowCache &&
                    TryReuseFlightCacheBySceneHash
                    (
                        cacheKey,
                        flightFile!,
                        extractedScene,
                        flightOptions!,
                        flightSig!,
                        partHashCache,
                        ref flightSceneHash
                    ))
                    flightResult = cacheStore.TryReadFlight(flightFile!, flightOptions!.SceneVersion, flightOptions.CustomizationVersion, flightSig!, cancel);

                if (flightResult == null)
                {
                    flightSceneHash ??= SceneGeometryHasher.ComputeFlightSceneHash(extractedScene, partHashCache);
                    var buildFlightOptions = flightOptions! with
                    {
                        SceneHash = flightSceneHash
                    };
                    var builtFile = await workerClient.BuildFlightAsync
                                    (
                                        cacheKey,
                                        extractedScene,
                                        buildFlightOptions,
                                        p => SetFlightProgress(generation, (float)p),
                                        cancel
                                    );
                    CommitAndAttachFlight(generation, cacheKey, builtFile, flightFile!, buildFlightOptions, flightSig!, cancel);
                    return;
                }
            }

            cancel.ThrowIfCancellationRequested();

            if (!IsActiveGeneration(generation))
                return;

            dataStore.TryAttachFlight(cacheKey, flightResult.Data);
            log.Debug($"[NavDataLoader] 飞行导航已挂接: {cacheKey} (flight={flightReadMs:F1}ms)");
        }
        catch (OperationCanceledException)
        {
            // ignored
        }
        catch (Exception ex)
        {
            log.Error($"[NavDataLoader] 加载导航数据失败: {ex}");
        }
        finally
        {
            SetGroundProgress(generation, -1f);
            SetFlightProgress(generation, -1f);
        }
    }

    private async Task WaitTerritoryReadyAsync
    (
        CancellationToken cancel
    )
    {
        while (worldState.IsInCutscene ||
               !worldState.IsTerritoryFullyLoaded)
            await Task.Delay(16, cancel);
    }

    private GroundNavData CommitAndReadGround
    (
        string                          shardKey,
        string                          cacheKey,
        GroundBuildOptions              options,
        IReadOnlyList<GroundTileBucket> tiles,
        DiveLayerData                   diveLayer,
        FileInfo                        deltaFile,
        bool                            overwriteExisting,
        string                          groundSig,
        CancellationToken               cancel
    )
    {
        cacheStore.CommitGroundDelta(shardKey, cacheKey, options, tiles, diveLayer, deltaFile, overwriteExisting);
        var builtGround = cacheStore.TryReadGround(cacheKey, options.SceneVersion, options.CustomizationVersion, groundSig, cancel) ??
                          throw new InvalidOperationException("地面缓存写入后读取失败");
        return builtGround.Data;
    }

    private void PublishGround
    (
        long             generation,
        string           cacheKey,
        GroundNavData    groundData,
        SceneLinkCatalog linkCatalog,
        bool             flightSupported,
        string?          timingDetail = null
    )
    {
        if (!IsActiveGeneration(generation))
            return;

        Volatile.Write(ref isFlightSupported, flightSupported);
        dataStore.PublishGround(cacheKey, groundData, linkCatalog);
        SetGroundProgress(generation, -1f);

        log.Debug
        (
            string.IsNullOrEmpty(timingDetail) ?
                $"[NavDataLoader] 地面导航已就绪: {cacheKey}" :
                $"[NavDataLoader] 地面导航已就绪: {cacheKey} ({timingDetail})"
        );
    }

    private void CommitAndAttachFlight
    (
        long               generation,
        string             cacheKey,
        FileInfo           builtFlightFile,
        FileInfo           flightFile,
        FlightBuildOptions flightOptions,
        string             flightSig,
        CancellationToken  cancel
    )
    {
        cacheStore.MoveToCache(builtFlightFile, flightFile);
        var flightResult = cacheStore.TryReadFlight(flightFile, flightOptions.SceneVersion, flightOptions.CustomizationVersion, flightSig, cancel) ??
                           throw new InvalidOperationException("飞行缓存写入后读取失败");

        cancel.ThrowIfCancellationRequested();

        if (!IsActiveGeneration(generation))
            return;

        dataStore.TryAttachFlight(cacheKey, flightResult.Data);
        log.Debug($"[NavDataLoader] 飞行导航已挂接: {cacheKey}");
    }

    private bool TryReuseFlightCacheBySceneHash
    (
        string                             cacheKey,
        FileInfo                           flightFile,
        SceneExtractor                     extractedScene,
        FlightBuildOptions                 flightOptions,
        string                             flightSig,
        Dictionary<MeshPart, ContentHash>? partHashCache,
        ref ContentHash?                   flightSceneHash
    )
    {
        flightSceneHash ??= SceneGeometryHasher.ComputeFlightSceneHash(extractedScene, partHashCache);

        if (!cacheStore.TryRefreshFlightHeaderBySceneHash
            (
                flightFile,
                flightOptions.SceneVersion,
                flightOptions.CustomizationVersion,
                flightSig,
                flightSceneHash.Value
            ))
            return false;

        log.Debug($"[NavDataLoader] 飞行缓存几何哈希命中，跳过重建: {cacheKey}");
        return true;
    }

    private SceneExtractor ExtractBuildScene
    (
        SceneDefinition      scene,
        NavmeshCustomization customization,
        CancellationToken    cancel
    )
    {
        var extractor = new SceneExtractor(scene, dataManager);
        customization.CustomizeScene(extractor);
        cancel.ThrowIfCancellationRequested();
        return extractor;
    }

    internal static GroundBuildOptions CreateGroundOptions
    (
        SceneDefinition      scene,
        NavmeshCustomization customization
    ) =>
        customization.CustomizeGroundOptions(scene, new()) with
        {
            SceneVersion = SceneDefinition.SCENE_VERSION,
            CustomizationVersion = customization.Version
        };

    private bool IsActiveGeneration
    (
        long generation
    ) =>
        Volatile.Read(ref loadGeneration) == generation;

    private void SetGroundProgress
    (
        long  generation,
        float value
    )
    {
        if (IsActiveGeneration(generation))
            Volatile.Write(ref groundProgress, value);
    }

    private void SetFlightProgress
    (
        long  generation,
        float value
    )
    {
        if (IsActiveGeneration(generation))
            Volatile.Write(ref flightProgress, value);
    }

    private void SetGroundDiagnostics
    (
        long                   generation,
        GroundBuildDiagnostics diagnostics
    )
    {
        if (IsActiveGeneration(generation))
            Volatile.Write(ref groundBuildDiagnostics, diagnostics);
    }

    private void CancelAndClear()
    {
        CancellationTokenSource? previous;

        lock (stateLock)
        {
            Interlocked.Increment(ref loadGeneration);
            previous         = loadCancelSource;
            loadCancelSource = null;
        }

        previous?.Cancel();
        previous?.Dispose();
        navigationService.CancelAll();
        dataStore.Clear();
        Volatile.Write(ref isFlightSupported,         false);
        Volatile.Write(ref groundProgress,            -1f);
        Volatile.Write(ref flightProgress,            -1f);
        Volatile.Write(ref groundBuildDiagnostics,    null);
        Volatile.Write(ref groundPlannedTileCount,    -1);
        Volatile.Write(ref groundCacheHitTileCount,   -1);
        Volatile.Write(ref groundTilesToBuildCount,   -1);
        Volatile.Write(ref groundCacheReadMs,         -1d);
        Volatile.Write(ref groundSceneCaptureMs,      -1d);
        Volatile.Write(ref groundSceneExtractMs,      -1d);
        Volatile.Write(ref groundSceneTilePlanMs,     -1d);
        Volatile.Write(ref groundDiveLayerMs,         -1d);
        Volatile.Write(ref groundMissingTileLookupMs, -1d);
        Volatile.Write(ref groundCommitAndReadMs,     -1d);
    }
}
