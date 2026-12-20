using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class StackLogDriver(LogOptions options, Func<string, ILogDriver> resolve) : ILogDriver
{
    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) =>
        Task.WhenAll(options.Stack.Where(name => entry.Level <= options.Levels[name])
            .Select(name => DeliverAsync(name, entry, cancellationToken)));

    private async Task DeliverAsync(string name, LogEntry entry, CancellationToken cancellationToken) =>
        await resolve(name).WriteAsync(entry, cancellationToken).ConfigureAwait(false);
}
