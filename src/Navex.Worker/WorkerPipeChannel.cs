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

    private int progressDone;

    private int progressPermille;

    private int progressSentValue = -1;

    private Task reporterTask = Task.CompletedTask;

    public void StartProgressLoop() =>
        reporterTask = Task.Run(RunProgressLoopAsync);

    public void SetProgress
    (
        double progress
    ) =>
        Interlocked.Exchange(ref progressPermille, (int)Math.Clamp(Math.Round(progress * 1000d), 0, 999));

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
            var payload = JsonSerializer.SerializeToUtf8Bytes(message, jsonOptions);
            var length  = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
            await pipe.WriteAsync(length);
            await pipe.WriteAsync(payload);
            await pipe.FlushAsync();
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
        var current = Volatile.Read(ref progressPermille);
        if (current == progressSentValue)
        {
            return;
        }

        progressSentValue = current;
        await WriteMessageAsync(new("progress", new(current / 1000d), null));
    }
}
