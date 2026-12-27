using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Runs a central database command on tenant databases, one after the other, and stops at the first failure.</summary>
internal abstract class TenantDatabaseCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantVisits visits, IApplicationExceptionHandler exceptions, string command)
    : TenantCommand(manager)
{
    private static readonly string[] Flags = ["pretend", "force", "no-history-check"];
    private static readonly string[] Values = ["step", "class"];

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Every failure must end with the list of the tenants that are done, failed, and not started.")]
    protected sealed override async Task<int> RunAsync(ConsoleContext context)
    {
        databases.EnsureSupported();
        var tenants = await SelectAsync(context).ConfigureAwait(false);
        string[] arguments = [command, .. Options(context)];
        for (var index = 0; index < tenants.Count; index++)
        {
            var tenant = tenants[index];
            context.Output.Line($"{tenant.Code}:");
            try
            {
                context.Output.Line(await databases.RunAsync(tenant, arguments, context.CancellationToken).ConfigureAwait(false));
            }
            catch (Exception error) when (!context.CancellationToken.IsCancellationRequested)
            {
                await ReportFailureAsync(context, tenant, error).ConfigureAwait(false);
                Summarize(context, tenants, index);
                return CommandExitCodes.Failure;
            }
        }

        context.Output.Info($"Done: {Codes(tenants)}");
        return CommandExitCodes.Success;
    }

    private static IEnumerable<string> Options(ConsoleContext context) =>
    [
        .. Flags.Where(context.HasOption).Select(static flag => "--" + flag),
        .. Values.Where(context.HasOption).Select(value => $"--{value}={context.Option(value)}"),
    ];

    private static void Summarize(ConsoleContext context, IReadOnlyList<Tenant> tenants, int failed)
    {
        context.Output.Line($"Done: {Codes(tenants.Take(failed))}");
        context.Output.Line($"Failed: {tenants[failed].Code}");
        context.Output.Line($"Not started: {Codes(tenants.Skip(failed + 1))}");
    }

    private static string Codes(IEnumerable<Tenant> tenants) =>
        string.Join(", ", tenants.Select(static tenant => tenant.Code)) is { Length: > 0 } codes ? codes : "none";

    private async Task ReportFailureAsync(ConsoleContext context, Tenant tenant, Exception error)
    {
        var reason = Describe(error);
        if (reason is null)
            await exceptions.ReportAsync(error, context.CancellationToken).ConfigureAwait(false);
        context.Output.Error($"Tenant '{tenant.Code}' failed: {reason ?? "the database did not answer as expected. The log has the details."}");
    }

    private async Task<IReadOnlyList<Tenant>> SelectAsync(ConsoleContext context)
    {
        if (context.Option("tenant") is not { } code)
        {
            var all = await store.ListAsync(context.CancellationToken).ConfigureAwait(false);
            return [.. all.Where(tenant =>
                tenant.Status is TenantStatus.Active or TenantStatus.Paused && visits.Check(tenant) != TenantAccess.Elsewhere)];
        }

        var tenant = await FindAsync(store, context, code).ConfigureAwait(false);
        return tenant.Status switch
        {
            TenantStatus.Closed => throw new TenancyException($"Tenant '{code}' is closed."),
            TenantStatus.Provisioning => throw new TenancyException($"Tenant '{code}' is not ready. Run 'tenant:create {code}' to continue its creation."),
            _ => [tenant],
        };
    }
}
