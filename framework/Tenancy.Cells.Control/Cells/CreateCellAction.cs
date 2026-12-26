using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Creates a cell: its row, its login and its rights. Then it waits for the first processes, and opens the cell.
/// The id of the operation is the id of the cell, so each run knows what belongs to it.
/// </summary>
internal sealed class CreateCellAction(
    ControlDatabase central, ControlSettings settings, CreateCellCheck check, CellServers servers, CellLogins logins, CellRemoval removal, TimeProvider time)
    : OperationAction<CreateCellInput>("cell.create", CellInputJson.Default.CreateCellInput)
{
    private static readonly TimeSpan ProcessLimit = TimeSpan.FromMinutes(5);
    private static readonly string[] Roles = ["serve", "queue", "schedule"];

    protected override async Task RunAsync(CreateCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var (version, line) = input.Check();
        var verifier = ScramVerifier.Create(settings.CellPassword(input.Name));
        var cells = await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false);
        if (cells.Find(cell => cell.Name == input.Name) is { } known && IsFinished(known, input, version, run))
        {
            run.Output.Line($"  Cell '{input.Name}' is already {known.Status}, so nothing is left to do.");
            return;
        }

        await check.RunAsync(run.Id, input, cells, cancellationToken).ConfigureAwait(false);
        await InsertAsync(input, line, run, cancellationToken).ConfigureAwait(false);
        var login = CellLogins.NameOf(input.Name, run.Id);
        await logins.CreateAsync(run, input.Server, login, verifier, cancellationToken).ConfigureAwait(false);
        await servers.ForEachAsync(run.Session.Sql, input.Server, async (sql, server) =>
        {
            await run.StepAsync($"take the public rights from the tenant databases on {CellServers.Describe(server)}", cancellationToken).ConfigureAwait(false);
            var databases = await CreateCellCheck.ListDatabasesAsync(run.Session.Sql, server, cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync("close_databases", cancellationToken, ("databases", databases)).ConfigureAwait(false);
        }).ConfigureAwait(false);
        await run.StepAsync($"give login '{login}' its rights on the central tables", cancellationToken).ConfigureAwait(false);
        await run.Session.Sql.ExecuteAsync("grant_central_rights", cancellationToken, ("login", login)).ConfigureAwait(false);
        await WaitAsync(version, login, input, cells.Exists(cell => cell.Id != run.Id && cell.Status != CellStatus.Retired), run, cancellationToken).ConfigureAwait(false);
        await ActivateAsync(input, version, login, run, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task CancelAsync(CreateCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = (await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false)).Find(cell => cell.Id == run.Id);

        // The row comes first and goes last, so without it nothing is left.
        if (cell is null)
            return;
        if (cell.Status != CellStatus.Creating)
        {
            throw new TenancyException(
                $"Cell '{input.Name}' is already {cell.Status}, so there is no way back. Finish this operation with 'operation:retry {run.Id}'. Then 'cell:drain' and 'cell:retire' remove the cell.");
        }

        await IdleCell.RunAsync(central, () => removal.RunAsync(cell, cell.DatabaseServer, run, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Decides whether the cell is complete, by this operation or by an earlier one with the same values.</summary>
    /// <exception cref="TenancyException">The name belongs to another cell.</exception>
    private static bool IsFinished(CellRow cell, CreateCellInput input, string version, OperationRun run)
    {
        if (cell.Id == run.Id)
            return cell.Status != CellStatus.Creating;
        if (cell.Status == CellStatus.Creating)
        {
            throw new TenancyException(
                $"Another operation already creates cell '{cell.Name}' with other values. Continue it with 'operation:retry {cell.Id}', or remove the cell with 'cell:retire {cell.Name}'.");
        }

        return cell.Status == CellStatus.Active && (cell.Version, cell.DatabaseServer) == (version, input.Server) && CellAddress.IsSame(cell.ApiUrl, input.Url)
            ? true
            : throw new TenancyException($"Cell '{cell.Name}' already exists with other values, and is {cell.Status}. Choose another name.");
    }

    private static async Task InsertAsync(CreateCellInput input, string line, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"add cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        await run.Session.Sql.ExecuteAsync(
            "insert_cell",
            cancellationToken,
            ("id", run.Id),
            ("name", input.Name),
            ("version_line", line),
            ("database_server", input.Server)).ConfigureAwait(false);
        var cell = await CellRow.GetAsync(run.Session.Sql, input.Name, cancellationToken).ConfigureAwait(false);
        if (cell.Id != run.Id)
            throw new NothingLeftClosedException($"Somebody else added cell '{input.Name}' at the same moment.");
    }

    /// <summary>Waits until one process of each role answers with the right version.</summary>
    /// <param name="hasOthers">Whether another cell exists. The first one already closed the installation without cells, so only its end or its removal opens that again.</param>
    private async Task WaitAsync(
        string version, string login, CreateCellInput input, bool hasOthers, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"wait for the processes of cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        run.Output.Line($"  Start {string.Join(", ", Roles)} of version {version} with APP_INSTANCE={input.Name}, DB_USERNAME={login} and TENANCY_DB_USERNAME={login}.");
        run.Output.Line($"  The password of both logins is the one that you gave the control tool. The login has no rights on the tables of your application yet.");
        string[] missing = [];
        var isComplete = await Waiting.UntilAsync(async token =>
        {
            var processes = await ProcessRow.ListAsync(run.Session.Sql, run.Id, token).ConfigureAwait(false);
            missing = [.. Roles.Except(processes.Where(process => process.Version == version && !process.IsStopping && process.Silence < ProcessRow.SilentAfter).Select(static process => process.Role))];
            return missing.Length == 0;
        }, ProcessLimit, time, cancellationToken).ConfigureAwait(false);
        if (isComplete)
            return;
        var reason = $"No process of version {version} answered in {ProcessLimit.TotalMinutes:0} minutes for: {string.Join(", ", missing)}. The cell gets no tenants and no requests. Start its processes, and repeat the command, or remove the cell with 'operation:cancel {run.Id}'.";
        throw hasOthers ? new NothingLeftClosedException(reason) : new TenancyException(reason);
    }

    private static async Task ActivateAsync(CreateCellInput input, string version, string login, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"open cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        await run.Session.TransactionAsync(async () =>
        {
            var changed = await run.Session.Sql.ExecuteAsync(
                "activate_cell",
                cancellationToken,
                ("id", run.Id),
                ("api_url", input.Url),
                ("version", version),
                ("database_login", login),
                ("description", input.Description)).ConfigureAwait(false);
            return changed == 1
                ? await CellRouting.RaiseAsync(run.Session, cancellationToken).ConfigureAwait(false)
                : throw new TenancyException($"Cell '{input.Name}' changed while this operation ran.");
        }, cancellationToken).ConfigureAwait(false);
    }
}
