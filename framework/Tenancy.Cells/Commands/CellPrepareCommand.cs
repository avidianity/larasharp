using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("cell:prepare {move}", "Check and migrate the database that a move brings to this cell.")]
internal sealed class CellPrepareCommand(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenancyManager tenancy, CellDirectory directory, CellGate gate, CellProcess process)
    : TenantCommand(manager)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (!process.HasCell)
            throw new TenancyException("This command runs in a cell. Set APP_INSTANCE to the name of the cell.");
        var tenant = await FindTenantAsync(context.Argument("move")!, context.CancellationToken).ConfigureAwait(false);
        gate.Prepare(tenant);
        try
        {
            await tenancy.RunAsync(tenant, services => CheckOwnerAsync(services, tenant, context.CancellationToken)).ConfigureAwait(false);
        }
        catch (Exception error) when (IsClosed(error))
        {
            throw new TenancyException(
                $"Database '{tenant.DatabaseName}' is not open for cell '{process.Cell}' yet. The move opens it after the copy, and then prints this command. " +
                "When the move already printed it, check the settings TENANCY_DB_* of this cell.",
                error);
        }

        context.Output.Line(await databases.RunAsync(tenant, ["migrate"], context.CancellationToken).ConfigureAwait(false));
        context.Output.Info($"Database '{tenant.DatabaseName}' of tenant '{tenant.Code}' is ready for cell '{process.Cell}'.");
        return CommandExitCodes.Success;
    }

    /// <summary>The copy does not exist at first. Later it accepts no connection, or not this login.</summary>
    private static bool IsClosed(Exception? error) => error switch
    {
        null => false,
        PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName or PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.ObjectNotInPrerequisiteState } => true,
        _ => IsClosed(error.InnerException),
    };

    /// <summary>Returns the tenant with the database that it has after the move.</summary>
    private async Task<Tenant> FindTenantAsync(string value, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(value, out var id) || await directory.FindMoveAsync(id, cancellationToken).ConfigureAwait(false) is not { } move)
            throw new TenancyException($"There is no move '{value}'.");
        if (move.TargetCell != process.Cell)
            throw new TenancyException($"Move '{value}' goes to cell '{move.TargetCell}'. Run this command there.");
        if (move.State != "copying")
            throw new TenancyException($"Move '{value}' is in state '{move.State}'. A database is prepared only in state 'copying'.");
        var tenant = await store.FindAsync(move.TenantId, cancellationToken).ConfigureAwait(false);
        return tenant! with { DatabaseName = TenantDatabaseName.Validate(move.TargetDatabase) };
    }

    /// <summary>A copy keeps the owners of the source, and only an owner can change a table, function or type.</summary>
    private static async Task CheckOwnerAsync(IServiceProvider services, Tenant tenant, CancellationToken cancellationToken)
    {
        var sql = CellsSql.On(services.GetRequiredService<IDatabaseConnection>().OnWrite());
        var foreign = new List<string>();
        foreach (var query in (string[])["list_foreign_tables", "list_foreign_routines", "list_foreign_types"])
            foreign.AddRange(await sql.ListAsync(query, static reader => reader.GetString(0), cancellationToken).ConfigureAwait(false));
        if (foreign.Count > 0)
            throw new TenancyException(
                $"Database '{tenant.DatabaseName}' has objects of another login. Run these statements in this database as an administrator, and then run 'cell:prepare' again:\n"
                + string.Join('\n', foreign.Select(static statement => statement + ";")));
    }
}
