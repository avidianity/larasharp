using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Migrations;

public sealed partial class MigrationRunner
{
    public async Task<string> RefreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        if (resolved.Pretend)
            return await PretendRefreshAsync(cancellationToken).ConfigureAwait(false);
        var files = LoadFiles();
        await PreflightDestructiveAsync(resolved, isRefresh: true, files, cancellationToken).ConfigureAwait(false);
        if (!files.Any(RequiresSessionLock))
        {
            return await RunTransactionalAsync(async ct =>
            {
                var targets = await PrepareRollbackAsync(files, resolved, resetAll: true, ct).ConfigureAwait(false);
                foreach (var file in targets)
                    await RevertFileAsync(file, ct).ConfigureAwait(false);
                var reset = targets.Length == 0 ? "Nothing to rollback." : MigrationFormatter.FormatRolledBack(targets);
                if (!await dialect.IsInitializedAsync(connection, ct).ConfigureAwait(false))
                    await dialect.BootstrapAsync(connection, ct).ConfigureAwait(false);
                var migrated = await ApplyFreshFilesAsync(files, resolved, ct).ConfigureAwait(false);
                var output = reset + Environment.NewLine + migrated;
                return await AppendSeedCoreAsync(output, resolved, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        var resetOut = await ResetAsync(resolved, cancellationToken).ConfigureAwait(false);
        var migratedOut = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        return await AppendSeedAsync(resetOut + Environment.NewLine + migratedOut, resolved, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> FreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        if (resolved.Pretend)
            return MigrationFormatter.FormatPretendMigrate(LoadFiles());
        var files = LoadFiles();
        await PreflightDestructiveAsync(resolved, isRefresh: false, files, cancellationToken).ConfigureAwait(false);
        await dialect.EnsureDatabaseAsync(connection, cancellationToken).ConfigureAwait(false);
        if (!files.Any(RequiresSessionLock))
        {
            return await RunTransactionalAsync(async ct =>
            {
                await dialect.WipeAsync(connection, ct).ConfigureAwait(false);
                await dialect.BootstrapAsync(connection, ct).ConfigureAwait(false);
                var migrated = await ApplyFreshFilesAsync(files, resolved, ct).ConfigureAwait(false);
                return await AppendSeedCoreAsync(migrated, resolved, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        await WipeAsync(resolved, cancellationToken).ConfigureAwait(false);
        var migratedOut = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        return await AppendSeedAsync(migratedOut, resolved, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ApplyFreshFilesAsync(MigrationFile[] files, MigrationOptions resolved, CancellationToken cancellationToken)
    {
        foreach (var file in files)
            await ApplyFileAsync(file, batch: 1, cancellationToken).ConfigureAwait(false);
        await dialect.VerifyAfterMigrateAsync(connection, resolved.RequireHistoryTriggers, cancellationToken).ConfigureAwait(false);
        return MigrationFormatter.FormatStatus(files, [], batch: 1);
    }

    private async Task PreflightDestructiveAsync(MigrationOptions options, bool isRefresh, MigrationFile[] files, CancellationToken cancellationToken)
    {
        var applied = isRefresh ? await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false) : null;
        MigrationPreflight.ValidateDestructive(connection, dialect, migrationsFolder, queriesFolder, seeders, files, applied, options);
    }

    private async Task<string> AppendSeedAsync(string output, MigrationOptions options, CancellationToken cancellationToken)
    {
        if (!options.Seed)
            return output;
        var seeded = await SeedAsync(options, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(output) ? seeded : output + Environment.NewLine + seeded;
    }

    private async Task<string> AppendSeedCoreAsync(string output, MigrationOptions options, CancellationToken cancellationToken)
    {
        if (!options.Seed)
            return output;
        var seeded = await RunSeedCoreAsync(options, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(output) ? seeded : output + Environment.NewLine + seeded;
    }
}
