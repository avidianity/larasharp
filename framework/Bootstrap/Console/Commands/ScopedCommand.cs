using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal abstract class ScopedCommand<T>(string root, string signature) : RuntimeCommand(signature)
    where T : notnull
{
    protected virtual bool ValidateMultiServer => true;

    public sealed override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ConsoleHost.RunAsync(Definition, root, (services, token) =>
            ExecuteAsync(services.GetRequiredService<T>(), arguments, output, token), ValidateMultiServer, RunningCommand.Of(Signature), cancellationToken);
    }

    protected abstract Task ExecuteAsync(T service, Arguments arguments, TextWriter output, CancellationToken token);

    protected static async Task CheckAsync(Task<int> operation)
    {
        if (await operation.ConfigureAwait(false) != 0)
            throw new InvalidOperationException();
    }

    protected static async Task CheckErrorAsync(Func<TextWriter, Task<int>> operation)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        if (await operation(error).ConfigureAwait(false) != 0)
        {
            var message = error.ToString().Trim();
            throw new InvalidOperationException(message.Length > 0 ? message : null);
        }
    }
}
