using Dalamud.Plugin.Services;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Ground.Enums;
using Navex.Core.Build.Worker;
using Navex.Core.Data;
using Navex.Core.Data.Ground;
using Navex.Customization;
using Navex.Customization.Abstractions;
using Navex.Game;
using Navex.Game.Scene;
using Navex.Hosting;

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

    private float groundProgress = -1f;

    private float flightProgress = -1f;

    private bool isFlightSupported;

    public float GroundLoadProgress =>
        Volatile.Read(ref groundProgress);

    public float FlightLoadProgress =>
        Volatile.Read(ref flightProgress);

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

        var cts = new CancellationTokenSource();

        lock (stateLock)
        {
            loadCancelSource = cts;
        }

        _ = Task.Run(() => RunTwoStageLoadAsync(allowCache, cts.Token), cts.Token);
        return true;
    }

    private async Task RunTwoStageLoadAsync
    (
        bool              allowCache,
        CancellationToken cancel
    )
    {
        Volatile.Write(ref groundProgress, 0f);
        Volatile.Write(ref flightProgress, -1f);

        try
        {
            while (worldState.IsInCutscene ||
                   !worldState.IsTerritoryFullyLoaded)
                await Task.Delay(100, cancel);

            var (cacheKey, shardKey, scene) = await framework.Run
                                              (
                                                  () =>
                                                  {
                                                      var captured = layoutService.CaptureActiveScene();
                                                      return new CapturedScene(layoutService.GetCacheKey(captured), layoutService.GetShardKey(captured), captured);
                                                  },
                                                  cancel
                                              );

            var customization   = customizationSource.ResolveForScene(scene);
            var groundOptions   = CreateGroundOptions(scene, customization);
            var groundSig       = groundOptions.ComputeBuildSignature();
            var links           = BuildLogicalLinks(scene, customization);
            var flightSupported = customization.IsFlyingSupported(scene);

            var groundResult = allowCache ?
                                   cacheStore.TryReadGround(cacheKey, groundOptions.CustomizationVersion, groundSig, cancel) :
                                   null;

            var flightOptions = flightSupported ?
                                    new FlightBuildOptions
                                    {
                                        CustomizationVersion = customization.Version
                                    } :
                                    null;
            var flightSig = flightSupported ?
                                FlightBuildOptions.ComputeBuildSignature() :
                                null;
            var flightFile = flightSupported ?
                                 cacheStore.GetFlightCacheFile(cacheKey) :
                                 null;
            var flightResult = flightSupported &&
                               allowCache ?
                                   cacheStore.TryReadFlight(flightFile!, flightOptions!.CustomizationVersion, flightSig!, cancel) :
                                   null;

            SceneExtractor? extractedScene = null;

            if (groundResult == null)
            {
                extractedScene = ExtractBuildScene(scene, customization, cancel);
                var tilePlan  = GroundTileBucketer.CreatePlan(extractedScene, groundOptions);
                var diveLayer = DiveLayerBuilder.Build(extractedScene, cancel);
                var missingBuckets = allowCache ?
                                         cacheStore.FindMissingTiles(shardKey, tilePlan.Tiles) :
                                         [.. tilePlan.Tiles];

                if (missingBuckets.Count == 0)
                {
                    cacheStore.SaveGroundManifest(cacheKey, shardKey, groundOptions, tilePlan.Tiles, diveLayer);
                    groundResult = cacheStore.TryReadGround(cacheKey, groundOptions.CustomizationVersion, groundSig, cancel) ??
                                   throw new InvalidOperationException("地面清单写入后读取失败");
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

                    if (flightSupported &&
                        flightResult == null)
                    {
                        var builtFlightFile = await workerClient.BuildAllAsync
                                              (
                                                  cacheKey,
                                                  extractedScene,
                                                  groundOptions,
                                                  flightOptions!,
                                                  tileTargets,
                                                  p => Volatile.Write(ref groundProgress, (float)p),
                                                  builtDeltaFile =>
                                                  {
                                                      cancel.ThrowIfCancellationRequested();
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
                                                      PublishGround(cacheKey, builtGround, links, true);
                                                      Volatile.Write(ref flightProgress, 0f);
                                                  },
                                                  p => Volatile.Write(ref flightProgress, (float)p),
                                                  cancel
                                              );

                        CommitAndAttachFlight(cacheKey, builtFlightFile, flightFile!, flightOptions!, flightSig!, cancel);
                        return;
                    }

                    var subsetScene = GroundTileBucketer.ExtractSubsetScene(extractedScene, missingBuckets);
                    var builtFile = await workerClient.BuildGroundAsync
                                    (
                                        cacheKey,
                                        subsetScene,
                                        groundOptions,
                                        tileTargets,
                                        p => Volatile.Write(ref groundProgress, (float)p),
                                        cancel
                                    );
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
                    cancel.ThrowIfCancellationRequested();
                    PublishGround(cacheKey, committedGround, links, flightSupported);
                    goto LoadFlight;
                }
            }

            cancel.ThrowIfCancellationRequested();
            PublishGround(cacheKey, groundResult.Data, links, flightSupported);

            LoadFlight:

            if (!flightSupported)
            {
                log.Debug($"[NavDataLoader] 当前区域不支持飞行，跳过飞行导航构建: {cacheKey}, IntendedUse={scene.TerritoryIntendedUse}");
                return;
            }

            Volatile.Write(ref flightProgress, 0f);

            if (flightResult == null)
            {
                extractedScene ??= ExtractBuildScene(scene, customization, cancel);
                var builtFile = await workerClient.BuildFlightAsync
                                (
                                    cacheKey,
                                    extractedScene,
                                    flightOptions!,
                                    p => Volatile.Write(ref flightProgress, (float)p),
                                    cancel
                                );
                CommitAndAttachFlight(cacheKey, builtFile, flightFile!, flightOptions!, flightSig!, cancel);
                return;
            }

            cancel.ThrowIfCancellationRequested();
            dataStore.TryAttachFlight(cacheKey, flightResult.Data);
            log.Debug($"[NavDataLoader] 飞行导航已挂接: {cacheKey}");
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
            Volatile.Write(ref groundProgress, -1f);
            Volatile.Write(ref flightProgress, -1f);
        }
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
        var builtGround = cacheStore.TryReadGround(cacheKey, options.CustomizationVersion, groundSig, cancel) ??
                          throw new InvalidOperationException("地面缓存写入后读取失败");
        return builtGround.Data;
    }

    private void PublishGround
    (
        string         cacheKey,
        GroundNavData  groundData,
        LogicalLinkSet links,
        bool           flightSupported
    )
    {
        Volatile.Write(ref isFlightSupported, flightSupported);
        dataStore.PublishGround(cacheKey, groundData, links);
        Volatile.Write(ref groundProgress, -1f);
        log.Debug($"[NavDataLoader] 地面导航已就绪: {cacheKey}");
    }

    private void CommitAndAttachFlight
    (
        string             cacheKey,
        FileInfo           builtFlightFile,
        FileInfo           flightFile,
        FlightBuildOptions flightOptions,
        string             flightSig,
        CancellationToken  cancel
    )
    {
        cacheStore.MoveToCache(builtFlightFile, flightFile);
        var flightResult = cacheStore.TryReadFlight(flightFile, flightOptions.CustomizationVersion, flightSig, cancel) ??
                           throw new InvalidOperationException("飞行缓存写入后读取失败");

        cancel.ThrowIfCancellationRequested();
        dataStore.TryAttachFlight(cacheKey, flightResult.Data);
        log.Debug($"[NavDataLoader] 飞行导航已挂接: {cacheKey}");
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
            CustomizationVersion = customization.Version
        };

    internal static LogicalLinkSet BuildLogicalLinks
    (
        SceneDefinition      scene,
        NavmeshCustomization customization
    )
    {
        var baseLinks = BuildLogicalLinks(customization);

        if (scene.IntraZoneTeleports.Count == 0)
            return baseLinks;

        var autoLinks  = new List<LogicalLink>(scene.IntraZoneTeleports.Count);
        var nextAutoID = -1;

        foreach (var tp in scene.IntraZoneTeleports)
            autoLinks.Add(new(nextAutoID--, tp.Start, tp.End, LogicalLinkKind.Teleport, false, 0f, 0.5f, tp.ConditionMask));

        return baseLinks.AddRange(autoLinks);
    }

    internal static LogicalLinkSet BuildLogicalLinks
    (
        NavmeshCustomization customization
    )
    {
        var builder = new OffMeshConnectionBuilder();
        customization.CustomizeOffMeshConnections(builder);
        var built = builder.Build();

        if (built.Count == 0)
            return LogicalLinkSet.Empty;

        var links = new List<LogicalLink>(built.Count);

        foreach (var conn in built)
        {
            var kind = (NavmeshOffMeshKind)conn.Kind switch
            {
                NavmeshOffMeshKind.Teleport            => LogicalLinkKind.Teleport,
                NavmeshOffMeshKind.ClientPath          => LogicalLinkKind.ClientPath,
                NavmeshOffMeshKind.GeneratedDropDown   => LogicalLinkKind.Drop,
                NavmeshOffMeshKind.GeneratedUpwardJump => LogicalLinkKind.Jump,
                _                                      => LogicalLinkKind.Shortcut
            };

            var distanceScale = kind is LogicalLinkKind.Teleport or LogicalLinkKind.ClientPath ?
                                    0f :
                                    1f;

            links.Add
            (
                new
                (
                    conn.UserId,
                    conn.Start,
                    conn.End,
                    kind,
                    conn.Bidirectional,
                    distanceScale,
                    0.5f
                )
            );
        }

        return new(links);
    }

    private void CancelAndClear()
    {
        CancellationTokenSource? previous;

        lock (stateLock)
        {
            previous         = loadCancelSource;
            loadCancelSource = null;
        }

        previous?.Cancel();
        previous?.Dispose();
        navigationService.CancelAll();
        dataStore.Clear();
        Volatile.Write(ref isFlightSupported, false);
        Volatile.Write(ref groundProgress,    -1f);
        Volatile.Write(ref flightProgress,    -1f);
    }
}
