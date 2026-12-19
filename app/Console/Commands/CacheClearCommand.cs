using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands;

internal sealed class CacheClearCommand(string root) : ScopedCommand<CacheStore>(root, "cache:clear")
{
    protected override Task ExecuteAsync(CacheStore service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.ClearAsync();
}
