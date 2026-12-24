using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Plugin.Services;
using Navex.Core.Build;
using Navex.Core.Build.Abstractions;
using Navex.Core.Build.Ground;
using Navex.Core.Build.Worker;
using Navex.Hosting;
using System.Diagnostics;

namespace Navex.Runtime;

public sealed class WorkerBuildClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        IncludeFields = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    private readonly PluginPaths paths;

    private readonly IPluginLog log;

    private int nextBuildSequence;

    public WorkerBuildClient
    (
        PluginPaths paths,
        IPluginLog  log
    )
    {
        this.paths = paths;
        this.log   = log;
        paths.WorkerStateDirectory.Create();
    }

    public async Task<FileInfo> BuildGroundAsync
    (
        string                                 cacheKey,
        BuildScene                             scene,
        GroundBuildOptions                     options,
        IReadOnlyList<WorkerGroundTileTarget>? groundTileTargets,
        Action<double>?                        onProgress,
        Action<GroundBuildDiagnostics>?        onDiagnostics,
        CancellationToken                      cancel
    )
    {
        var outputPath = CreateTempPath(cacheKey, "tiles.delta");
        var response = await RunWorkerAsync
                       (
                           cacheKey,
                           scene,
                           BuildTargetKind.Ground,
                           outputPath,
                           null,
                           options,
                           null,
                           groundTileTargets,
                           onProgress == null ?
                               null :
                               (_, progress) => onProgress(progress),
                           onDiagnostics,
                           null,
                           cancel
                       );

        return string.IsNullOrWhiteSpace(response.GroundOutputPath) ||
               !File.Exists(response.GroundOutputPath) ?
                   throw new InvalidOperationException("外置构建未生成地面瓦片增量包") :
                   new(response.GroundOutputPath);
    }

    public async Task<FileInfo> BuildFlightAsync
    (
        string             cacheKey,
        BuildScene         scene,
        FlightBuildOptions options,
        Action<double>?    onProgress,
        CancellationToken  cancel
    )
    {
        var outputPath = CreateTempPath(cacheKey, "flight.nvx");
        var response = await RunWorkerAsync
                       (
                           cacheKey,
                           scene,
                           BuildTargetKind.Flight,
                           null,
                           outputPath,
                           null,
                           options,
                           null,
                           onProgress == null ?
                               null :
                               (_, progress) => onProgress(progress),
                           null,
                           null,
                           cancel
                       );

        return string.IsNullOrWhiteSpace(response.FlightOutputPath) ||
               !File.Exists(response.FlightOutputPath) ?
                   throw new InvalidOperationException("外置构建未生成飞行缓存文件") :
                   new(response.FlightOutputPath);
    }

    public async Task<FileInfo> BuildAllAsync
    (
        string                                 cacheKey,
        BuildScene                             scene,
        GroundBuildOptions                     groundOptions,
        FlightBuildOptions                     flightOptions,
        IReadOnlyList<WorkerGroundTileTarget>? groundTileTargets,
        Action<double>?                        onGroundProgress,
        Action<FileInfo>?                      onGroundReady,
        Action<double>?                        onFlightProgress,
        Action<GroundBuildDiagnostics>?        onGroundDiagnostics,
        CancellationToken                      cancel
    )
    {
        var groundOutputPath = CreateTempPath(cacheKey, "tiles.delta");
        var flightOutputPath = CreateTempPath(cacheKey, "flight.nvx");
        var response = await RunWorkerAsync
                       (
                           cacheKey,
                           scene,
                           BuildTargetKind.All,
                           groundOutputPath,
                           flightOutputPath,
                           groundOptions,
                           flightOptions,
                           groundTileTargets,
                           (stage, progress) =>
                           {
                               switch (stage)
                               {
                                   case BuildTargetKind.Ground:
                                       onGroundProgress?.Invoke(progress);
                                       break;

                                   case BuildTargetKind.Flight:
                                       onFlightProgress?.Invoke(progress);
                                       break;
                               }
                           },
                           onGroundDiagnostics,
                           onGroundReady,
                           cancel
                       );

        return string.IsNullOrWhiteSpace(response.FlightOutputPath) ||
               !File.Exists(response.FlightOutputPath) ?
                   throw new InvalidOperationException("外置构建未生成飞行缓存文件") :
                   new(response.FlightOutputPath);
    }

    private async Task<WorkerBuildResponse> RunWorkerAsync
    (
        string                                 cacheKey,
        BuildScene                             scene,
        BuildTargetKind                        target,
        string?                                groundOutputPath,
        string?                                flightOutputPath,
        GroundBuildOptions?                    groundOptions,
        FlightBuildOptions?                    flightOptions,
        IReadOnlyList<WorkerGroundTileTarget>? groundTileTargets,
        Action<BuildTargetKind, double>?       onProgress,
        Action<GroundBuildDiagnostics>?        onDiagnostics,
        Action<FileInfo>?                      onGroundReady,
        CancellationToken                      cancel
    )
    {
        paths.WorkerStateDirectory.Create();

        var buildId      = CreateBuildId(cacheKey);
        var scenePath    = Path.Combine(paths.WorkerStateDirectory.FullName, $"{buildId}.scene.bin");
        var manifestPath = Path.Combine(paths.WorkerStateDirectory.FullName, $"{buildId}.manifest.json");
        var pipeName     = $"navex-worker-{Environment.ProcessId}-{buildId}";

        await using (var sceneStream = new FileStream
                         (scenePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 22, FileOptions.SequentialScan | FileOptions.Asynchronous))
        await using (var sceneWriter = new BinaryWriter(sceneStream, Encoding.UTF8, true))
        {
            scene.Write(sceneWriter);
            sceneWriter.Flush();
            await sceneStream.FlushAsync(cancel);
        }

        var manifest = new WorkerBuildManifest
        (
            scenePath,
            cacheKey,
            target,
            groundOutputPath,
            flightOutputPath,
            groundOptions,
            flightOptions,
            groundTileTargets != null ?
                [.. groundTileTargets] :
                null
        );

        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), new UTF8Encoding(false), cancel);

        await using var pipe       = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var       process    = StartWorker(pipeName, manifestPath, target);
        var             stderrTask = ReadStderrLimitedAsync(process.StandardError, STDERR_LIMIT_CHARS);
        var             exitTask   = process.WaitForExitAsync(cancel);

        try
        {
            var connectTask   = pipe.WaitForConnectionAsync(cancel);
            var completedTask = await Task.WhenAny(connectTask, exitTask);

            if (completedTask == exitTask)
            {
                await exitTask;
                var stderr = await TryAwaitStderrAsync(stderrTask);
                throw new InvalidOperationException(FormatDisconnectMessage("外置构建进程提前退出", process, stderr));
            }

            await connectTask;

            WorkerBuildResponse? response = null;

            while (response == null)
            {
                WorkerBuildMessage message;

                try
                {
                    message = await ReadMessageAsync(pipe, cancel);
                }
                catch (EndOfStreamException)
                {
                    var exited = await WaitForProcessExitBrieflyAsync(process, DISCONNECT_EXIT_WAIT_MS);
                    var stderr = await TryAwaitStderrAsync(stderrTask);
                    throw new InvalidOperationException
                    (
                        exited ?
                            FormatDisconnectMessage("外置构建管道提前断开",         process, stderr) :
                            FormatDisconnectMessage("外置构建管道提前断开（进程尚未退出）", null,    stderr)
                    );
                }

                switch (message.Type)
                {
                    case "progress":
                        if (message.Progress != null)
                            onProgress?.Invoke(message.Progress.Stage, message.Progress.Progress);

                        break;

                    case "diagnostics":
                        if (message.Diagnostics != null)
                            onDiagnostics?.Invoke(message.Diagnostics);

                        break;

                    case "stage_completed":
                        if (message.StageResult == null)
                            throw new InvalidOperationException("外置构建阶段结果为空");

                        if (message.StageResult.Target == BuildTargetKind.Ground)
                        {
                            if (string.IsNullOrWhiteSpace(message.StageResult.OutputPath) ||
                                !File.Exists(message.StageResult.OutputPath))
                                throw new InvalidOperationException("外置构建未生成地面瓦片增量包");

                            onGroundReady?.Invoke(new(message.StageResult.OutputPath));
                        }

                        break;

                    case "final":
                        response = message.Response ?? throw new InvalidOperationException("外置构建返回空结果");
                        break;

                    default:
                        throw new InvalidOperationException($"未知外置构建消息类型: {message.Type}");
                }
            }

            if (!response.Success)
                throw new InvalidOperationException($"外置构建失败: {response.Error}");

            await exitTask;

            if (process.ExitCode != 0)
            {
                var stderr = await TryAwaitStderrAsync(stderrTask);
                throw new InvalidOperationException(FormatDisconnectMessage("外置构建进程退出码异常", process, stderr));
            }

            log.Debug($"[WorkerBuildClient] {target} 外置构建完成，耗时 {response.DurationMs:f1} ms");
            return response;
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                }
                catch
                {
                    // ignored
                }
            }

            TryDelete(scenePath);
            TryDelete(manifestPath);
        }
    }

    private Process StartWorker
    (
        string          pipeName,
        string          manifestPath,
        BuildTargetKind target
    )
    {
        var workerPath = Path.Combine(paths.PluginDirectory.FullName, "Navex.Worker.exe");

        if (!File.Exists(workerPath))
            throw new FileNotFoundException("找不到 Navex.Worker.exe", workerPath);

        var startInfo = new ProcessStartInfo
        {
            FileName              = workerPath,
            WorkingDirectory      = paths.PluginDirectory.FullName,
            UseShellExecute       = false,
            CreateNoWindow        = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add("--manifest");
        startInfo.ArgumentList.Add(manifestPath);
        startInfo.ArgumentList.Add("--target");
        startInfo.ArgumentList.Add(target.ToString().ToLowerInvariant());

        var processorCount = Environment.ProcessorCount;
        var reservedCores  = Math.Clamp(processorCount / 4, 2, 6);
        var workerThreads  = Math.Max(1, processorCount - reservedCores);
        startInfo.Environment["DOTNET_PROCESSOR_COUNT"] = workerThreads.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["DOTNET_gcServer"]        = "1";

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 Navex.Worker.exe");
        process.PriorityClass = ProcessPriorityClass.Normal;
        return process;
    }

    private string CreateTempPath
    (
        string cacheKey,
        string suffix
    ) =>
        Path.Combine(paths.WorkerStateDirectory.FullName, $"{CreateBuildId(cacheKey)}.{suffix}");

    private string CreateBuildId
    (
        string cacheKey
    )
    {
        var safe = string.Concat
        (
            cacheKey.Select
            (static c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ?
                             c :
                             '_'
            )
        );
        return $"{safe}.{Environment.ProcessId}.{Interlocked.Increment(ref nextBuildSequence):X}";
    }

    private static async Task<string> ReadStderrLimitedAsync
    (
        StreamReader reader,
        int          maxChars
    )
    {
        var builder = new StringBuilder();
        var buffer  = new char[512];

        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory());

                if (read == 0)
                    break;

                if (builder.Length < maxChars)
                {
                    var remaining = maxChars - builder.Length;
                    builder.Append(buffer, 0, Math.Min(read, remaining));
                }
            }
        }
        catch
        {
            // ignored
        }

        return builder.ToString().Trim();
    }

    private static async Task<string> TryAwaitStderrAsync
    (
        Task<string> stderrTask
    )
    {
        try
        {
            var completed = await Task.WhenAny(stderrTask, Task.Delay(STDERR_WAIT_MS));
            return completed == stderrTask ?
                       await stderrTask :
                       string.Empty;
        }
        catch
        {
            // ignored
            return string.Empty;
        }
    }

    private static async Task<bool> WaitForProcessExitBrieflyAsync
    (
        Process process,
        int     timeoutMs
    )
    {
        if (process.HasExited)
            return true;

        try
        {
            using var waitCts = new CancellationTokenSource(timeoutMs);
            await process.WaitForExitAsync(waitCts.Token);
            return process.HasExited;
        }
        catch
        {
            // ignored
            return process.HasExited;
        }
    }

    private static string FormatDisconnectMessage
    (
        string   prefix,
        Process? process,
        string   stderr
    )
    {
        var builder = new StringBuilder(prefix);

        if (process is { HasExited: true })
            builder.Append($"，退出码: 0x{process.ExitCode:X8} ({process.ExitCode})");

        if (!string.IsNullOrEmpty(stderr))
            builder.Append($"，stderr: {stderr}");

        return builder.ToString();
    }

    private static async Task<WorkerBuildMessage> ReadMessageAsync
    (
        Stream            stream,
        CancellationToken cancel
    )
    {
        var lenBuf = new byte[sizeof(int)];
        await ReadExactlyAsync(stream, lenBuf, cancel);

        var len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);

        if (len is <= 0 or > 16 * 1024 * 1024)
            throw new InvalidOperationException($"外置构建消息长度异常: {len}");

        var payload = new byte[len];
        await ReadExactlyAsync(stream, payload, cancel);

        return JsonSerializer.Deserialize<WorkerBuildMessage>(payload, JsonOptions) ??
               throw new InvalidOperationException("外置构建消息解析为空");
    }

    private static async Task ReadExactlyAsync
    (
        Stream            stream,
        byte[]            buffer,
        CancellationToken cancel
    )
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancel);

            if (read == 0)
                throw new EndOfStreamException("外置构建管道提前断开");

            offset += read;
        }
    }

    private static void TryDelete
    (
        string path
    )
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // ignored
        }
    }

    #region 常量

    private const int STDERR_LIMIT_CHARS = 4096;

    private const int DISCONNECT_EXIT_WAIT_MS = 2000;

    private const int STDERR_WAIT_MS = 500;

    #endregion
}
