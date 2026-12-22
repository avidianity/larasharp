using Larasharp.Framework.Logging.Contracts;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class NullLogDriver : ILogDriver
{
    public static NullLogDriver Instance { get; } = new();

    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
}
