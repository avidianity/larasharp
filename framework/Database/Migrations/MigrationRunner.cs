using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Driver-agnostic SQL migration and seeding runner.</summary>
public sealed class MigrationRunner
{
    /// <summary>Key in <see cref="Exception.Data"/> holding the file name of the migration whose SQL failed.</summary>
    public const string FailedMigrationKey = "larasharp.migration";

    private readonly IDatabaseConnection connection;
    private readonly IDatabaseMigrationDialect dialect;
    private readonly string migrationsRoot;
    private readonly string migrationsFolder;
    private readonly string queriesFolder;
    private readonly IReadOnlyDictionary<string, ISeeder> seeders;

    public MigrationRunner(
        IDatabaseConnection connection,
        string? directory = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var driver = SqlFileCatalog.NormalizeDriver(connection.Driver.Name, nameof(connection));
        this.connection = connection;
        dialect = connection.Driver.Migrations;
        var baseDir = directory ?? Path.Combine(AppContext.BaseDirectory, "database");
        migrationsRoot = Path.Combine(baseDir, "migrations");
        migrationsFolder = Path.Combine(migrationsRoot, driver);
        queriesFolder = Path.Combine(baseDir, "queries");
        this.seeders = seeders ?? new Dictionary<string, ISeeder>(StringComparer.Ordinal);
    }

    public string Create(string name, bool includeDown = false) =>
        MigrationFile.Create(migrationsFolder, name, includeDown);

    public Task<string> StatusAsync(CancellationToken cancellationToken = default) =>
        RunTransactionalAsync(async ct =>
        {
            var files = LoadFiles();
            var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, ct).ConfigureAwait(false);
            MigrationFormatter.Verify(applied, files);
            return MigrationFormatter.FormatStatus(files, applied, batch: null);
        }, cancellationToken);

    public async Task<string> MigrateAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        if (resolved.Pretend)
            return await PretendMigrateAsync(cancellationToken).ConfigureAwait(false);
        await dialect.EnsureDatabaseAsync(connection, cancellationToken).ConfigureAwait(false);
        var files = LoadFiles();
        var needsSessionLock = false;
        var output = await RunTransactionalAsync(async ct =>
        {
            var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, ct).ConfigureAwait(false);
            MigrationFormatter.Verify(applied, files);
            var pending = files.Skip(applied.Count).ToArray();
            if (pending.Any(RequiresSessionLock))
            {
                needsSessionLock = true;
                return "";
            }
            if (applied.Count == 0 && !await dialect.IsInitializedAsync(connection, ct).ConfigureAwait(false))
                await dialect.BootstrapAsync(connection, ct).ConfigureAwait(false);
            var batch = MigrationFormatter.NextBatch(applied);
            foreach (var file in pending)
                await ApplyFileAsync(file, batch, ct).ConfigureAwait(false);
            await dialect.VerifyAfterMigrateAsync(connection, resolved.RequireHistoryTriggers, ct).ConfigureAwait(false);
            return MigrationFormatter.FormatStatus(files, applied, batch);
        }, cancellationToken).ConfigureAwait(false);
        return needsSessionLock
            ? await MigrateWithSessionLockAsync(files, resolved, cancellationToken).ConfigureAwait(false)
            : output;
    }

    public Task<string> RollbackAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(Validate(options), resetAll: false, cancellationToken);

    public Task<string> ResetAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        return RollbackCoreAsync(resolved, resetAll: true, cancellationToken);
    }

    public async Task<string> RefreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        if (resolved.Pretend)
            return await PretendRefreshAsync(cancellationToken).ConfigureAwait(false);
        await PreflightDestructiveAsync(resolved, isRefresh: true, cancellationToken).ConfigureAwait(false);
        var reset = await ResetAsync(resolved, cancellationToken).ConfigureAwait(false);
        var migrated = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        var output = string.IsNullOrEmpty(reset) ? migrated : reset + Environment.NewLine + migrated;
        return await AppendSeedAsync(output, resolved, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> FreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        if (resolved.Pretend)
            return MigrationFormatter.FormatPretendMigrate(LoadFiles());
        await PreflightDestructiveAsync(resolved, isRefresh: false, cancellationToken).ConfigureAwait(false);
        await dialect.EnsureDatabaseAsync(connection, cancellationToken).ConfigureAwait(false);
        await WipeAsync(resolved, cancellationToken).ConfigureAwait(false);
        var migrated = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        return await AppendSeedAsync(migrated, resolved, cancellationToken).ConfigureAwait(false);
    }

    public Task<string> WipeAsync(CancellationToken cancellationToken = default) =>
        WipeAsync(options: null, cancellationToken);

    public Task<string> WipeAsync(MigrationOptions? options, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        EnsureDestructiveAllowed(resolved);
        return dialect.ExecuteWipeAsync(connection, RunTransactionalAsync, cancellationToken);
    }

    public Task<string> SeedAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default) =>
        RunTransactionalAsync(async ct =>
        {
            var resolved = Validate(options);
            var (label, seeder) = MigrationFormatter.ResolveSeeder(seeders, resolved);
            if (seeder is not null)
            {
                await seeder.SeedAsync(connection, ct).ConfigureAwait(false);
                return label;
            }
            MigrationFormatter.ValidateSeed(connection, queriesFolder, seeders, resolved with { Seed = true });
            await connection.ExecuteFileAsync("seed", cancellationToken: ct).ConfigureAwait(false);
            return label;
        }, cancellationToken);

    private async Task<string> MigrateWithSessionLockAsync(MigrationFile[] files, MigrationOptions options, CancellationToken cancellationToken)
    {
        var output = "";
        await dialect.WithSessionLockAsync(connection, async ct =>
        {
            var applied = await ReadAppliedAsync(bootstrap: true, files.Length + 1, ct).ConfigureAwait(false);
            MigrationFormatter.Verify(applied, files);
            var batch = MigrationFormatter.NextBatch(applied);
            foreach (var file in files.Skip(applied.Count))
                await ExecuteUnderModeAsync(file, token => ApplyFileAsync(file, batch, token), ct).ConfigureAwait(false);
            await dialect.VerifyAfterMigrateAsync(connection, options.RequireHistoryTriggers, ct).ConfigureAwait(false);
            output = MigrationFormatter.FormatStatus(files, applied, batch);
        }, cancellationToken).ConfigureAwait(false);
        return output;
    }

    private async Task<string> PretendMigrateAsync(CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        MigrationFormatter.Verify(applied, files);
        return MigrationFormatter.FormatPretendMigrate(files.Skip(applied.Count).ToArray());
    }

    private async Task<string> PretendRefreshAsync(CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        MigrationFormatter.Verify(applied, files);
        var targets = MigrationFormatter.SelectRollbackTargets(files, applied, step: null, resetAll: true);
        MigrationFormatter.EnsureHasDown(targets);
        var reset = targets.Length == 0 ? "Nothing to rollback." : MigrationFormatter.FormatPretendRollback(targets);
        return reset + Environment.NewLine + MigrationFormatter.FormatPretendMigrate(files);
    }

    private async Task<string> RollbackCoreAsync(MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        if (options.Pretend)
            return await PretendRollbackAsync(files, options, resetAll, cancellationToken).ConfigureAwait(false);
        var needsSessionLock = false;
        var output = await RunTransactionalAsync(async ct =>
        {
            var targets = await PrepareRollbackAsync(files, options, resetAll, ct).ConfigureAwait(false);
            if (targets.Length == 0)
                return "Nothing to rollback.";
            if (targets.Any(RequiresSessionLock))
            {
                needsSessionLock = true;
                return "";
            }
            foreach (var file in targets)
                await RevertFileAsync(file, ct).ConfigureAwait(false);
            return MigrationFormatter.FormatRolledBack(targets);
        }, cancellationToken).ConfigureAwait(false);
        return needsSessionLock
            ? await RollbackWithSessionLockAsync(files, options, resetAll, cancellationToken).ConfigureAwait(false)
            : output;
    }

    private async Task<string> PretendRollbackAsync(MigrationFile[] files, MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var targets = await PrepareRollbackAsync(files, options, resetAll, cancellationToken).ConfigureAwait(false);
        return targets.Length == 0 ? "Nothing to rollback." : MigrationFormatter.FormatPretendRollback(targets);
    }

    private async Task<string> RollbackWithSessionLockAsync(MigrationFile[] files, MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var output = "Nothing to rollback.";
        await dialect.WithSessionLockAsync(connection, async ct =>
        {
            var targets = await PrepareRollbackAsync(files, options, resetAll, ct).ConfigureAwait(false);
            if (targets.Length == 0)
                return;
            foreach (var file in targets)
                await ExecuteUnderModeAsync(file, token => RevertFileAsync(file, token), ct).ConfigureAwait(false);
            output = MigrationFormatter.FormatRolledBack(targets);
        }, cancellationToken).ConfigureAwait(false);
        return output;
    }

    private async Task<MigrationFile[]> PrepareRollbackAsync(MigrationFile[] files, MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        MigrationFormatter.Verify(applied, files);
        var targets = MigrationFormatter.SelectRollbackTargets(files, applied, options.Step, resetAll);
        MigrationFormatter.EnsureHasDown(targets);
        return targets;
    }

    private static bool RequiresSessionLock(MigrationFile file) =>
        file.NoTransaction || file.WithoutForeignKeys;

    private async Task ExecuteUnderModeAsync(MigrationFile file, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (file.NoTransaction || file.WithoutForeignKeys)
        {
            await action(cancellationToken).ConfigureAwait(false);
            return;
        }
        await connection.WithContextAsync(NewContext(), _ => action(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyFileAsync(MigrationFile file, int batch, CancellationToken cancellationToken)
    {
        if (file.WithoutForeignKeys)
        {
            await dialect.ApplyWithoutForeignKeysAsync(connection, file, batch, cancellationToken).ConfigureAwait(false);
            return;
        }
        await ExecuteSqlAsync(file.Name, file.UpSql, file.NoTransaction, cancellationToken).ConfigureAwait(false);
        await dialect.RecordAsync(connection, new AppliedMigration(file.Name, file.Checksum, batch), cancellationToken).ConfigureAwait(false);
    }

    private async Task RevertFileAsync(MigrationFile file, CancellationToken cancellationToken)
    {
        if (file.WithoutForeignKeys)
        {
            await dialect.RevertWithoutForeignKeysAsync(connection, file, cancellationToken).ConfigureAwait(false);
            return;
        }
        await ExecuteSqlAsync(file.Name, file.DownSql!, file.NoTransaction, cancellationToken).ConfigureAwait(false);
        await dialect.RemoveAsync(connection, file.Name, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteSqlAsync(string name, string sql, bool noTransaction, CancellationToken cancellationToken)
    {
        dialect.ValidateMigrationSql(name, sql, noTransaction);
        try
        {
            if (noTransaction)
                await dialect.ExecuteNoTransactionAsync(connection, name, sql, cancellationToken).ConfigureAwait(false);
            else
                await connection.ExecuteAsync(SqlQuery.Raw(sql), cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error)
        {
            error.Data[FailedMigrationKey] = name;
            throw;
        }
    }

    private Task<string> RunTransactionalAsync(Func<CancellationToken, Task<string>> work, CancellationToken cancellationToken) =>
        dialect.WithTransactionLockAsync(
            connection,
            outerCt => connection.WithContextAsync(NewContext(), async _ =>
            {
                await dialect.AcquireTransactionLockAsync(connection, outerCt).ConfigureAwait(false);
                return await work(outerCt).ConfigureAwait(false);
            }, outerCt),
            cancellationToken);

    private async Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(bool bootstrap, int limit, CancellationToken cancellationToken)
    {
        if (!await dialect.IsInitializedAsync(connection, cancellationToken).ConfigureAwait(false))
        {
            if (!bootstrap)
                return [];
            await dialect.BootstrapAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        return await dialect.ReadAppliedAsync(connection, limit, cancellationToken).ConfigureAwait(false);
    }

    private async Task PreflightDestructiveAsync(MigrationOptions options, bool isRefresh, CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        var applied = isRefresh ? await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false) : null;
        MigrationFormatter.ValidateDestructive(connection, dialect, migrationsFolder, queriesFolder, seeders, files, applied, options);
    }

    private MigrationFile[] LoadFiles() =>
        MigrationFile.LoadDirectory(migrationsRoot, migrationsFolder);

    private async Task<string> AppendSeedAsync(string output, MigrationOptions options, CancellationToken cancellationToken)
    {
        if (!options.Seed)
            return output;
        var seeded = await SeedAsync(options, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(output) ? seeded : output + Environment.NewLine + seeded;
    }

    private static MigrationOptions Validate(MigrationOptions? options)
    {
        var resolved = options ?? MigrationOptions.Default;
        resolved.Validate();
        return resolved;
    }

    private void EnsureDestructiveAllowed(MigrationOptions options)
    {
        if (options.ProhibitDestructive || (connection is DatabaseConnection { IsDestructiveProhibited: true }))
            throw MigrationFailure.MarkSafe(new InvalidOperationException("Destructive database commands are prohibited."));
    }

    private static DatabaseSessionContext NewContext() =>
        new("migration", Guid.NewGuid().ToString("N"));
}
