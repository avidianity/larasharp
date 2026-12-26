using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Processes;
using Larasharp.Framework.Tenancy.Tenants;
using System.Text.Json;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>Finds what stops a move, and changes nothing. Every method throws a <see cref="TenancyException"/> with the reason.</summary>
internal sealed class MoveCheck(ControlDatabase central, NewTenantDatabase databases)
{
    private const string DataKey = "APP_KEY";
    private static readonly string[] Roles = ["serve", "queue", "schedule"];

    /// <summary>Checks that a cell can serve the tenant after the switch.</summary>
    internal async Task RequireReadyAsync(CellRow cell, CancellationToken cancellationToken)
    {
        if (cell.Status != CellStatus.Active)
            throw new TenancyException($"Cell '{cell.Name}' is {cell.Status}, and only an active cell takes tenants.");
        await RequireLoginAsync(cell, cancellationToken).ConfigureAwait(false);
        await RequireProcessesAsync(cell, cancellationToken).ConfigureAwait(false);
    }

    internal async Task RequireLoginAsync(CellRow cell, CancellationToken cancellationToken)
    {
        if (cell.DatabaseLogin is null)
            throw new TenancyException($"Cell '{cell.Name}' has no database login.");
        if (await databases.FindWrongLoginAsync(cell, cancellationToken).ConfigureAwait(false) is { } problem)
            throw new TenancyException(problem);
    }

    /// <summary>Checks that a process of each role answers with the version of the cell.</summary>
    internal async Task RequireProcessesAsync(CellRow cell, CancellationToken cancellationToken)
    {
        var processes = await ProcessRow.ListAsync(central.Sql, cell.Id, cancellationToken).ConfigureAwait(false);
        string[] missing =
        [
            .. Roles.Except(
                processes.Where(process => process.Version == cell.Version && !process.IsStopping && process.Silence < ProcessRow.SilentAfter).Select(static process => process.Role),
                StringComparer.Ordinal),
        ];
        if (missing.Length > 0)
            throw new TenancyException($"No process of cell '{cell.Name}' with version {cell.Version} answers for: {string.Join(", ", missing)}. Start its processes first.");
    }

    internal static ApplicationDescription Describe(CellRow cell) =>
        cell.ReadDescription() is { } description && ApplicationDescription.FindMissingFields(cell.StoredDescription!).Count == 0
            ? description
            : throw new TenancyException($"Cell '{cell.Name}' has no complete description, so nobody knows its keys, jobs and migrations. {cell.DescribeAgain}");

    /// <summary>Checks that the new version can read and run everything that the old one wrote.</summary>
    internal static void RequireCompatible(CellRow source, CellRow target)
    {
        if (Version.Parse(target.VersionLine) < Version.Parse(source.VersionLine))
            throw new TenancyException($"Cell '{target.Name}' has version {target.VersionLine}, which is older than {source.VersionLine} in cell '{source.Name}'.");
        if (FindKeyProblems(source, target).ToList() is { Count: > 0 } problems)
            throw new TenancyException(string.Join(Environment.NewLine, problems.Select(static problem => CellText.Clean(problem, limit: 1000))));
    }

    /// <summary>
    /// The new cell reads what the old one wrote, also long ago with a previous key. While the old cell still accepts such a key,
    /// nobody has decided that the data of the tenant does not need it any more. So a previous key that is missing also stops the move.
    /// The other direction matters for the time after the move, because a token of the new cell can come to the old one after a way back.
    /// </summary>
    private static IEnumerable<string> FindKeyProblems(CellRow source, CellRow target)
    {
        var (written, known) = (Describe(source).Keys, Describe(target).Keys);
        return
        [
            .. KeyRule.FindProblems($"Cell '{target.Name}'", known, $"cell '{source.Name}'", written),
            .. KeyRule.FindOldKeys($"Cell '{target.Name}'", known, $"cell '{source.Name}'", written)
                .Select(problem => $"{problem} In that case remove the old keys from cell '{source.Name}' too. Otherwise add them to cell '{target.Name}'."),
            .. KeyRule.FindProblems($"Cell '{source.Name}'", written, $"cell '{target.Name}'", known),
        ];
    }

    /// <summary>Checks that the keys in the input are still the ones of the old cell, because a later way back compares with them.</summary>
    internal static void RequireSameKeys(MoveTenantInput input, CellRow source)
    {
        if (!DataKeysOf(source).SequenceEqual(input.SourceKeys ?? [], StringComparer.Ordinal))
            throw new TenancyException($"The keys of cell '{source.Name}' changed since this command started. Run 'tenant:move {input.Tenant} --to={input.Cell}' again.");
    }

    /// <summary>
    /// Checks that the old cell still has every key that it had when the tenant left, because rows of the old database can need each of them,
    /// and the way back deletes the only other database.
    /// </summary>
    internal async Task RequireOldKeysAsync(Guid finished, CellRow cell, CancellationToken cancellationToken)
    {
        var text = await central.Sql.FirstAsync("find_move_input", static reader => reader.GetString(0), cancellationToken, ("move", finished)).ConfigureAwait(false);
        var before = JsonSerializer.Deserialize(text!, MoveJson.Default.MoveTenantInput)!.SourceKeys ?? [];
        if (before.Except(DataKeysOf(cell), StringComparer.Ordinal).Count() is > 0 and var lost)
            throw new TenancyException($"Cell '{cell.Name}' does not know {lost} of the keys for {DataKey} that it had when the tenant left. The old database can still need {(lost == 1 ? "it" : "them")}. First add {(lost == 1 ? "this key" : "these keys")} there to APP_PREVIOUS_KEYS. {cell.DescribeAgain}");
    }

    /// <summary>Gets the fingerprints of the keys that encrypt rows. The other settings only sign tokens and links, which end by themselves.</summary>
    internal static IReadOnlyList<string> DataKeysOf(CellRow cell) => cell.ReadDescription()?.Keys.GetValueOrDefault(DataKey) ?? [];

    /// <summary>Checks that the applied migrations are the first ones of the new version.</summary>
    internal static void RequireKnownMigrations(IReadOnlyList<DescribedMigration> applied, CellRow target)
    {
        var first = Describe(target).Migrations.Tenant.Take(applied.Count).Select(static migration => (migration.Name, migration.Checksum)).ToHashSet();
        if (applied.FirstOrDefault(migration => !first.Contains((migration.Name, migration.Checksum))) is { } unknown)
            throw new TenancyException($"The migration '{CellText.Clean(unknown.Name)}' ran for the tenant, but it is not one of the first migrations of cell '{target.Name}', or its text is different there.");
    }

    /// <summary>Checks that the new version knows each queued and failed job of the tenant. Without the database queue there are none here.</summary>
    internal async Task RequireKnownJobsAsync(Guid tenant, CellRow target, CancellationToken cancellationToken)
    {
        if (!await central.Sql.IsTrueAsync("job_tables_exist", cancellationToken).ConfigureAwait(false))
            return;
        var names = await central.Sql.ListAsync(
            "list_tenant_job_names", static reader => reader.GetString(0), cancellationToken, ("tenant", tenant.ToString())).ConfigureAwait(false);
        string[] unknown = [.. names.Except(Describe(target).Jobs, StringComparer.Ordinal).Select(static name => $"'{CellText.Clean(name)}'")];
        if (unknown.Length > 0)
            throw new TenancyException($"Cell '{target.Name}' does not know these jobs that wait or failed for the tenant: {string.Join(", ", unknown)}. Let the old cell finish them, or delete the failed ones with queue:forget.");
    }
}
