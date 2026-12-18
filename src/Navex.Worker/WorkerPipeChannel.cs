using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Navex.Core.Build.Worker;

namespace Navex.Worker;

internal sealed class WorkerPipeChannel
(
    NamedPipeClientStream pipe,
    JsonSerializerOptions jsonOptions
) : IAsyncDisposable
{
    private readonly SemaphoreSlim writeGate = new(1, 1);

    private readonly Lock stateLock = new();

    private int progressDone;

    private BuildTargetKind progressStage;

    private int progressPermille = -1;

    private BuildTargetKind progressSentStage;

    private int progressSentValue = -1;

    private Task reporterTask = Task.CompletedTask;

    public void StartProgressLoop() =>
        reporterTask = Task.Run(RunProgressLoopAsync);

    public void SetProgress
    (
        BuildTargetKind stage,
        double          progress
    )
    {
        var permille = (int)Math.Clamp(Math.Round(progress * 1000d), 0, 999);

        lock (stateLock)
        {
            progressStage    = stage;
            progressPermille = permille;
        }
    }

    public async Task CompleteStageAsync
    (
        BuildTargetKind  completedStage,
        string           outputPath,
        BuildTargetKind? nextStage
    )
    {
        await writeGate.WaitAsync();

        try
        {
            lock (stateLock)
            {
                if (nextStage is { } next)
                {
                    progressStage     = next;
                    progressPermille  = 0;
                    progressSentStage = next;
                    progressSentValue = -1;
                }
                else
                    progressPermille = -1;
            }

            await WriteMessageCoreAsync
            (
                new
                (
                    "stage_completed",
                    null,
                    new(completedStage, outputPath),
                    null
                )
            );
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task StopProgressLoopAsync()
    {
        Volatile.Write(ref progressDone, 1);

        try
        {
            await reporterTask;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
    }

    public async Task WriteMessageAsync
    (
        WorkerBuildMessage message
    )
    {
        await writeGate.WaitAsync();

        try
        {
            await WriteMessageCoreAsync(message);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopProgressLoopAsync();
        writeGate.Dispose();
        await pipe.DisposeAsync();
    }

    private async Task WriteMessageCoreAsync
    (
        WorkerBuildMessage message
    )
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, jsonOptions);
        var length  = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await pipe.WriteAsync(length);
        await pipe.WriteAsync(payload);
        await pipe.FlushAsync();
    }

    private async Task RunProgressLoopAsync()
    {
        while (Volatile.Read(ref progressDone) == 0)
        {
            await ReportProgressIfNeededAsync();
            await Task.Delay(100);
        }

        await ReportProgressIfNeededAsync();
    }

    private async Task ReportProgressIfNeededAsync()
    {
        await writeGate.WaitAsync();

        try
        {
            BuildTargetKind stage;
            int             current;

            lock (stateLock)
            {
                stage   = progressStage;
                current = progressPermille;

                if (current < 0 ||
                    (stage   == progressSentStage &&
                     current == progressSentValue))
                    return;

                progressSentStage = stage;
                progressSentValue = current;
            }

            await WriteMessageCoreAsync(new("progress", new(stage, current / 1000d), null, null));
        }
        finally
        {
            writeGate.Release();
        }
    }
}
