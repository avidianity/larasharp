using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Cache.Commands;

[CommandSignature("cache:prune", "Delete expired entries from the configured application cache.")]
internal sealed class CachePruneCommand(CacheStore cache) : ICommand
{
    public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var deleted = await cache.PruneAsync(cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{deleted} expired cache entries deleted.").AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
