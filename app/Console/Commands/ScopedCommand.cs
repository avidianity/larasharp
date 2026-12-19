using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands;

internal abstract class ScopedCommand<T>(string root, string signature) : RuntimeCommand(signature)
    where T : notnull
{
    public sealed override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ConsoleHost.RunAsync(root, (services, token) =>
            ExecuteAsync(services.GetRequiredService<T>(), arguments, output, token));
    }

    protected abstract Task ExecuteAsync(T service, Arguments arguments, TextWriter output, CancellationToken token);

    protected static async Task CheckAsync(Task<int> operation)
    {
        if (await operation.ConfigureAwait(false) != 0)
            throw new InvalidOperationException();
    }
}
