using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Cache.Commands;

[CommandSignature("cache:clear", "Clear the configured application cache.", ChecksServers = false)]
internal sealed class CacheClearCommand(CacheStore cache) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        cache.ClearAsync(cancellationToken);
}
