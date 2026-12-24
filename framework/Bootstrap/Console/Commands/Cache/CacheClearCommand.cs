using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Cache;

internal sealed class CacheClearCommand(string root) : ScopedCommand<CacheStore>(root, "cache:clear")
{
    protected override bool ValidateMultiServer => false;

    protected override Task ExecuteAsync(CacheStore service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.ClearAsync();
}
