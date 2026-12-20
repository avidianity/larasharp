using Larasharp.Framework.Logging.Contracts;
namespace Larasharp.Framework.Logging.Drivers;

internal sealed class StreamLogDriver(TextWriter writer) : ILogDriver
{
    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) =>
        writer.WriteLineAsync(entry.Json.AsMemory(), cancellationToken);
}
