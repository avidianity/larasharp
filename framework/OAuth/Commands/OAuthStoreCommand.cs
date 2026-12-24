using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>A command that uses the OAuth tables, which exist only inside a scope when the application has scopes.</summary>
/// <remarks>The store resolves on use, because it needs the database of a scope.</remarks>
internal abstract class OAuthStoreCommand<TStore>(IServiceProvider services) : ConsoleCommand
    where TStore : notnull
{
    protected abstract string Name { get; }

    public sealed override Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (services.GetService<IScopedApplication>()?.ExplainMissingScope(Name) is not { } problem)
            return RunAsync(context, services.GetRequiredService<TStore>());

        context.Output.Error(problem);
        return Task.FromResult(CommandExitCodes.Failure);
    }

    protected abstract Task<int> RunAsync(ConsoleContext context, TStore store);
}
