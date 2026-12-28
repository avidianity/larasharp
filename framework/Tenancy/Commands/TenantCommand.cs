using Larasharp.Framework.Database;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Prints refusals and database failures without connection details. Other failures go to the exception handler.</summary>
internal abstract class TenantCommand(IDatabaseManager manager) : ConsoleCommand
{
    public sealed override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        try
        {
            return await RunAsync(context).ConfigureAwait(false);
        }
        catch (Exception error) when (Describe(error) is { } reason)
        {
            context.Output.Error(reason);
            return CommandExitCodes.Failure;
        }
    }

    protected abstract Task<int> RunAsync(ConsoleContext context);

    protected string? Describe(Exception error) =>
        error is TenancyException or TenantUnavailableException
            ? error.Message
            : MigrationFailure.Describe(error, manager.CentralConnection().Driver.DescribeFailure(error));

    protected static async Task<Tenant> FindAsync(TenantStore store, ConsoleContext context, string code) =>
        await store.FindByCodeAsync(code, context.CancellationToken).ConfigureAwait(false)
        ?? throw new TenancyException($"There is no tenant '{code}'.");

    protected static Task<Tenant> FindAsync(TenantStore store, ConsoleContext context) =>
        FindAsync(store, context, context.Argument("code")!);
}
