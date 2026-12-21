using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class StackLogDriver(IReadOnlyList<string> channels, LogOptions options, Func<string, ILogDriver> resolve) : ILogDriver
{
    internal StackLogDriver(LogOptions options, Func<string, ILogDriver> resolve)
        : this(options.Stack, options, resolve) { }

    public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) =>
        Task.WhenAll(channels.Where(name => entry.Level <= options.LevelFor(name))
            .Select(name => DeliverAsync(name, entry, cancellationToken)));

    private async Task DeliverAsync(string name, LogEntry entry, CancellationToken cancellationToken) =>
        await resolve(name).WriteAsync(entry, cancellationToken).ConfigureAwait(false);
}
