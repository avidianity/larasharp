using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal abstract class ScopedCommand<T>(string root) : RuntimeCommand
    where T : notnull
{
    public sealed override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ConsoleHost.RunAsync(Definition, root, (services, token) =>
            ExecuteAsync(services.GetRequiredService<T>(), arguments, output, token), Declaration, cancellationToken);
    }

    protected abstract Task ExecuteAsync(T service, Arguments arguments, TextWriter output, CancellationToken token);

    protected static Task CheckAsync(Task<int> operation) => CommandCheck.SucceedsAsync(operation);

    protected static Task CheckErrorAsync(Func<TextWriter, Task<int>> operation) => CommandCheck.SucceedsAsync(operation);
}
