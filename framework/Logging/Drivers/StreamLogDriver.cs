using Larasharp.Framework.Logging.Contracts;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class StreamLogDriver(TextWriter writer) : ILogDriver, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(entry.Json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}
