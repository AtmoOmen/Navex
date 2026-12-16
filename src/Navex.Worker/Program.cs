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
    {
        scene = BuildScene.Read(sceneReader);
    }

    channel.SetProgress(0d);
    channel.StartProgressLoop();

    string? builtGroundPath = null;
    string? builtFlightPath = null;

    var buildGround = target is BuildTargetKind.Ground or BuildTargetKind.All;
    var buildFlight = target is BuildTargetKind.Flight or BuildTargetKind.All;

    if (buildGround)
    {
        var outputPath = manifest.GroundOutputPath ??
                         throw new InvalidOperationException("缺少地面缓存输出路径");
        var options = manifest.GroundOptions ?? new GroundBuildOptions();
        var span = buildFlight ?
                       0.55d :
                       0.99d;
        var reporter = new ScaledProgressReporter(channel.SetProgress, 0d, span);

        var groundBuilder = new GroundNavBuilder();
        var groundData    = groundBuilder.Build(manifest.CacheKey, scene, options, reporter);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
            var codec = new GroundNavCodec();

            await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22, FileOptions.SequentialScan);
            await using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
            codec.Write(writer, groundData);
            writer.Flush();
            await stream.FlushAsync();
        }
        finally
        {
            groundData.Release();
        }

        builtGroundPath = outputPath;
    }

    if (buildFlight)
    {
        var outputPath = manifest.FlightOutputPath ??
                         throw new InvalidOperationException("缺少飞行缓存输出路径");
        var options = manifest.FlightOptions ?? new FlightBuildOptions();
        var start = buildGround ?
                        0.55d :
                        0d;
        var span = buildGround ?
                       0.44d :
                       0.99d;
        var reporter = new ScaledProgressReporter(channel.SetProgress, start, span);

        var flightBuilder = new FlightNavBuilder();
        var flightData    = flightBuilder.Build(manifest.CacheKey, scene, options, reporter);

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        var codec = new FlightNavCodec();

        await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22, FileOptions.SequentialScan);
        await using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        codec.Write(writer, flightData);
        writer.Flush();
        await stream.FlushAsync();

        builtFlightPath = outputPath;
    }

    await channel.StopProgressLoopAsync();

    await channel.WriteMessageAsync
    (
        new
        (
            "final",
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
            new(false, null, null, ex.ToString(), timer.Elapsed.TotalMilliseconds)
        )
    );
    return 1;
}

static BuildTargetKind ResolveTarget
(
    string?         option,
    BuildTargetKind fallback
)
{
    if (string.IsNullOrWhiteSpace(option))
    {
        return fallback;
    }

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
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }

    return null;
}
