using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Cache;

[CommandSignature("cache:clear", "Clear the configured application cache.", ChecksServers = false)]
internal sealed class CacheClearCommand(string root) : ScopedCommand<CacheStore>(root)
{
    protected override Task ExecuteAsync(CacheStore service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.ClearAsync();
}
