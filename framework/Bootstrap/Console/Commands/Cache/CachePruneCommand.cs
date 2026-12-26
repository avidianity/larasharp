using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Cache;

[CommandSignature("cache:prune", "Delete expired entries from the configured application cache.")]
internal sealed class CachePruneCommand(string root) : ScopedCommand<CacheStore>(root)
{
    protected override async Task ExecuteAsync(CacheStore service, Arguments arguments, TextWriter output, CancellationToken token)
    {
        var deleted = await service.PruneAsync(token).ConfigureAwait(false);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{deleted} expired cache entries deleted.").AsMemory(), token).ConfigureAwait(false);
    }
}
