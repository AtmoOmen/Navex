using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Flight;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Worker;
using Navex.Core.Codec;
using Navex.Core.Data;
using Navex.Worker;

var pipeName     = ReadOption(args, "--pipe");
var manifestPath = ReadOption(args, "--manifest");
var targetOption = ReadOption(args, "--target");

var jsonOptions = new JsonSerializerOptions
{
    IncludeFields = true,
    Converters =
    {
        new JsonStringEnumConverter()
    }
};

if (string.IsNullOrWhiteSpace(pipeName) ||
    string.IsNullOrWhiteSpace(manifestPath))
{
    Console.Error.WriteLine("Usage: Navex.Worker --pipe <name> --manifest <path> [--target ground|flight|all]");
    return 2;
}

var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
await pipe.ConnectAsync(30000);
await using var channel = new WorkerPipeChannel(pipe, jsonOptions);

var timer = Stopwatch.StartNew();

try
{
    var manifestJson = await File.ReadAllTextAsync(manifestPath, Encoding.UTF8);
    var manifest = JsonSerializer.Deserialize<WorkerBuildManifest>(manifestJson, jsonOptions) ??
                   throw new InvalidOperationException("构建清单为空");

    var target = ResolveTarget(targetOption, manifest.Target);

    BuildScene scene;

    await using (var sceneStream = new FileStream(manifest.ScenePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 22, FileOptions.SequentialScan))
    using (var sceneReader = new BinaryReader(sceneStream, Encoding.UTF8, true))
        scene = BuildScene.Read(sceneReader);

    channel.StartProgressLoop();

    string? builtGroundPath = null;
    string? builtFlightPath = null;

    switch (target)
    {
        case BuildTargetKind.All:
        {
            var       totalSlots       = Math.Max(1, Environment.ProcessorCount);
            using var concurrencySlots = new SemaphoreSlim(totalSlots, totalSlots);
            using var cancelSource     = new CancellationTokenSource();
            (builtGroundPath, builtFlightPath) = await BuildAllAsync(manifest, scene, channel, totalSlots, concurrencySlots, cancelSource);
            break;
        }

        case BuildTargetKind.Ground:
        {
            var outputPath = manifest.GroundOutputPath ??
                             throw new InvalidOperationException("缺少地面缓存输出路径");
            var options = manifest.GroundOptions ?? new GroundBuildOptions();

            channel.SetActiveStage(BuildTargetKind.Ground);
            channel.SetProgress(BuildTargetKind.Ground, 0d);
            var reporter = new ScaledProgressReporter(channel.SetProgress, BuildTargetKind.Ground, 0d, 0.99d);
            builtGroundPath = await BuildAndWriteGroundAsync
                              (
                                  scene,
                                  options,
                                  manifest.GroundTileTargets,
                                  outputPath,
                                  reporter,
                                  0,
                                  null,
                                  CancellationToken.None,
                                  channel.SetGroundDiagnostics
                              );
            break;
        }

        case BuildTargetKind.Flight:
        {
            var outputPath = manifest.FlightOutputPath ??
                             throw new InvalidOperationException("缺少飞行缓存输出路径");
            var options = manifest.FlightOptions ?? new FlightBuildOptions();

            channel.SetActiveStage(BuildTargetKind.Flight);
            channel.SetProgress(BuildTargetKind.Flight, 0d);
            builtFlightPath = await BuildAndWriteFlightAsync
                              (
                                  manifest.CacheKey,
                                  scene,
                                  options,
                                  outputPath,
                                  channel,
                                  0,
                                  null,
                                  CancellationToken.None
                              );
            break;
        }
    }

    await channel.StopProgressLoopAsync();

    await channel.WriteMessageAsync
    (
        new
        (
            "final",
            null,
            null,
            new(true, builtGroundPath, builtFlightPath, null, timer.Elapsed.TotalMilliseconds)
        )
    );
    return 0;
}
catch (Exception ex)
{
    await channel.StopProgressLoopAsync();
    await channel.WriteMessageAsync
    (
        new
        (
            "final",
            null,
            null,
            new(false, null, null, ex.ToString(), timer.Elapsed.TotalMilliseconds)
        )
    );
    return 1;
}

static async Task<(string GroundPath, string FlightPath)> BuildAllAsync
(
    WorkerBuildManifest     manifest,
    BuildScene              scene,
    WorkerPipeChannel       channel,
    int                     totalSlots,
    SemaphoreSlim           concurrencySlots,
    CancellationTokenSource cancelSource
)
{
    var groundOutputPath = manifest.GroundOutputPath ??
                           throw new InvalidOperationException("缺少地面缓存输出路径");
    var flightOutputPath = manifest.FlightOutputPath ??
                           throw new InvalidOperationException("缺少飞行缓存输出路径");
    var groundOptions = manifest.GroundOptions ?? new GroundBuildOptions();
    var flightOptions = manifest.FlightOptions ?? new FlightBuildOptions();

    var flightMaxConcurrency = Math.Min(6, totalSlots);
    var flightStartThreshold = totalSlots > 6 ?
                                   0.001d :
                                   0.80d;

    ThreadPool.GetMinThreads(out var minWorkerThreads, out var minIoThreads);
    var desiredWorkerThreads = (totalSlots * 2) + 4;

    if (minWorkerThreads < desiredWorkerThreads)
        ThreadPool.SetMinThreads(desiredWorkerThreads, minIoThreads);

    var flightToken = cancelSource.Token;
    var flightTaskLazy = new Lazy<Task<string>>
    (
        () => Task.Run
        (
            () => BuildAndWriteFlightAsync
            (
                manifest.CacheKey,
                scene,
                flightOptions,
                flightOutputPath,
                channel,
                flightMaxConcurrency,
                concurrencySlots,
                flightToken
            ),
            flightToken
        ),
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    try
    {
        channel.SetActiveStage(BuildTargetKind.Ground);
        channel.SetProgress(BuildTargetKind.Ground, 0d);
        channel.SetProgress(BuildTargetKind.Flight, 0d);

        var groundReporter = new ScaledProgressReporter
        (
            (stage, progress) =>
            {
                channel.SetProgress(stage, progress);

                if (progress >= flightStartThreshold)
                    _ = flightTaskLazy.Value;
            },
            BuildTargetKind.Ground,
            0d,
            0.99d
        );

        var builtGroundPath = await BuildAndWriteGroundAsync
                              (
                                  scene,
                                  groundOptions,
                                  manifest.GroundTileTargets,
                                  groundOutputPath,
                                  groundReporter,
                                  totalSlots,
                                  concurrencySlots,
                                  flightToken,
                                  channel.SetGroundDiagnostics
                              );

        var flightTask = flightTaskLazy.Value;
        await channel.CompleteStageAsync(BuildTargetKind.Ground, builtGroundPath, BuildTargetKind.Flight);

        var builtFlightPath = await flightTask;
        return (builtGroundPath, builtFlightPath);
    }
    catch
    {
        await cancelSource.CancelAsync();

        if (flightTaskLazy.IsValueCreated)
        {
            try
            {
                await flightTaskLazy.Value;
            }
            catch
            {
                // ignored
            }
        }

        throw;
    }
}

static async Task<string> BuildAndWriteGroundAsync
(
    BuildScene                     scene,
    GroundBuildOptions             options,
    WorkerGroundTileTarget[]?      tileTargets,
    string                         outputPath,
    IBuildProgressReporter         reporter,
    int                            maxDegreeOfParallelism,
    SemaphoreSlim?                 concurrencySlots,
    CancellationToken              cancel,
    Action<GroundBuildDiagnostics> reportDiagnostics
)
{
    var            workerStart = Stopwatch.GetTimestamp();
    GroundTilePlan plan;
    var            tilePlanStart = Stopwatch.GetTimestamp();

    if (tileTargets != null)
    {
        var targetMap = new Dictionary<int, ContentHash>(tileTargets.Length);

        foreach (var target in tileTargets)
            targetMap[target.TileIndex] = target.Hash;

        plan = GroundTileBucketer.CreateGeometryBuckets(scene, targetMap);
    }
    else
        plan = GroundTileBucketer.CreatePlan(scene, options);

    var tilePlanMs = Stopwatch.GetElapsedTime(tilePlanStart).TotalMilliseconds;

    var groundBuilder = new GroundNavBuilder
    {
        MaxDegreeOfParallelism = maxDegreeOfParallelism,
        ConcurrencySlots       = concurrencySlots
    };
    GroundBuildDiagnostics? latestDiagnostics = null;
    var                     tileBuildStart    = Stopwatch.GetTimestamp();
    var builtTiles = groundBuilder.BuildTiles
    (
        plan,
        null,
        options,
        reporter,
        snapshot =>
        {
            latestDiagnostics = snapshot;
            reportDiagnostics(snapshot);
        },
        cancel
    );
    var tileBuildWallMs = Stopwatch.GetElapsedTime(tileBuildStart).TotalMilliseconds;

    var deltaWriteStart = Stopwatch.GetTimestamp();
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");

    await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22, FileOptions.SequentialScan);
    await using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
    GroundTileDeltaCodec.Write(writer, builtTiles);
    writer.Flush();
    await stream.FlushAsync(cancel);
    var deltaWriteMs = Stopwatch.GetElapsedTime(deltaWriteStart).TotalMilliseconds;

    if (latestDiagnostics != null)
    {
        reportDiagnostics
        (
            latestDiagnostics with
            {
                TilePlanMs = tilePlanMs,
                TileBuildWallMs = tileBuildWallMs,
                DeltaWriteMs = deltaWriteMs,
                WorkerElapsedMs = Stopwatch.GetElapsedTime(workerStart).TotalMilliseconds
            }
        );
    }

    return outputPath;
}

static async Task<string> BuildAndWriteFlightAsync
(
    string             cacheKey,
    BuildScene         scene,
    FlightBuildOptions options,
    string             outputPath,
    WorkerPipeChannel  channel,
    int                maxDegreeOfParallelism,
    SemaphoreSlim?     concurrencySlots,
    CancellationToken  cancel
)
{
    var reporter = new ScaledProgressReporter(channel.SetProgress, BuildTargetKind.Flight, 0d, 0.99d);
    var flightBuilder = new FlightNavBuilder
    {
        MaxDegreeOfParallelism = maxDegreeOfParallelism,
        ConcurrencySlots       = concurrencySlots
    };
    var flightData = flightBuilder.Build(cacheKey, scene, options, reporter, cancel);

    Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
    var codec = new FlightNavCodec();

    await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22, FileOptions.SequentialScan);
    await using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
    codec.Write(writer, flightData);
    writer.Flush();
    await stream.FlushAsync(cancel);

    return outputPath;
}

static BuildTargetKind ResolveTarget
(
    string?         option,
    BuildTargetKind fallback
)
{
    if (string.IsNullOrWhiteSpace(option))
        return fallback;

    return Enum.TryParse<BuildTargetKind>(option, true, out var parsed) ?
               parsed :
               throw new ArgumentOutOfRangeException(nameof(option), option, "无效构建目标，仅支持 ground / flight / all");
}

static string? ReadOption
(
    string[] args,
    string   name
)
{
    for (var i = 0; i < args.Length - 1; ++i)
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];

    return null;
}
