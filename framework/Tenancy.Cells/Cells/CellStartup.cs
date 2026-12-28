using Larasharp.Framework.Queue;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Data.Common;
using System.Net.Sockets;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Checks the settings of the cell and connects the process to it.</summary>
internal sealed class CellStartup(
    DatabaseOptions database, IServiceProvider services, CellProcess process, CellGate gate, CellHeart heart, UnnamedCheck check, UnnamedGate unnamedGate, UnnamedWatch watch)
{
    private const int CommandRetries = 2;

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        if (process.IsUnattached)
            return;
        if (!process.HasCell)
        {
            await RefuseCellsAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            CheckSettings();
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TenancyException or InvalidOperationException || IsLostDatabase(error))
        {
            var reason = Explain(error);
            if (process.IsLongRunning)
                throw Refusal(reason.Message, error);
            // A command such as 'tenant:install' must run before the tables exist, so only work for a tenant fails.
            gate.Fail(reason);
        }
    }

    /// <summary>
    /// Reads the tenants of the cell. A command tries again after a slow or lost connection, because it can be one step of a longer operation,
    /// and its limit must be as short as the one of a heartbeat. The supervisor of a long-running process starts it again.
    /// </summary>
    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        for (var retries = process.IsLongRunning ? 0 : CommandRetries; ; retries--)
        {
            try
            {
                await heart.StartAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (retries > 0 && error is TimeoutException or SocketException or NpgsqlException { IsTransient: true } and not PostgresException)
            {
                // The next attempt has a new connection.
            }
        }
    }

    /// <summary>An installation without a name would see the tenants, jobs, and failed jobs of every cell.</summary>
    private async Task RefuseCellsAsync(CancellationToken cancellationToken)
    {
        if (database.ResolveDriverName(services) != CellsSql.Driver || !database.IsConfigured(services))
            return;
        string? reason;
        try
        {
            reason = await check.FindReasonAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsLostDatabase(error))
        {
            if (process.IsLongRunning)
                throw Refusal(UnnamedCheck.NoAnswer, error);
            // A command such as 'list' needs no database. The database can answer again soon, so only work for a tenant fails.
            unnamedGate.Fail(new TenancyException(UnnamedCheck.NoAnswer, error));
            return;
        }

        if (reason is not null)
            throw Refusal(reason);
        if (process.IsLongRunning)
            watch.Start();
    }

    /// <summary>On macOS, Npgsql throws a plain socket error when the server closes the connection while it opens.</summary>
    private static bool IsLostDatabase(Exception error) => error is DbException or TimeoutException or SocketException;

    private void CheckSettings()
    {
        if (database.ResolveDriverName(services) != CellsSql.Driver)
            throw new TenancyException("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.");
        var options = services.RequireStore();
        if (options.Get<QueueOptions>().Connection != "database")
            throw new TenancyException("Cells keep their jobs in the central database. Set QUEUE_CONNECTION=database.");
        if (!options.Get<AppOptions>().MultiServer)
            throw new TenancyException("The processes of a cell can run on several machines. Set APP_MULTI_SERVER=true, so the start checks that they share their state.");
    }

    private TenancyException Explain(Exception error) => error switch
    {
        TenancyException known => known,
        PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName } =>
            new TenancyException("The tables of the cells do not exist. Run 'cell:install' and then 'migrate'.", error),
        PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } =>
            new TenancyException($"The database login of cell '{process.Cell}' has no rights on the tables of the cells. Grant them, and start again.", error),
        _ => new TenancyException($"Cell '{process.Cell}' could not read its tenants. Check that the central database runs and that the DB settings are correct.", error),
    };

    /// <summary>Stops the start like a wrong setting does. The console shows the message, because it contains no connection details.</summary>
    private static InvalidDataException Refusal(string message, Exception? cause = null)
    {
        var error = new InvalidDataException(message, cause);
        error.Data["larasharp.config.safe"] = true;
        return error;
    }
}
