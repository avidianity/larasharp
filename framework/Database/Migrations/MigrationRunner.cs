using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Driver-agnostic SQL migration and seeding runner.</summary>
public sealed class MigrationRunner
{
    private readonly IDatabaseConnection connection;
    private readonly IDatabaseMigrationDialect dialect;
    private readonly string migrationsFolder;
    private readonly IReadOnlyDictionary<string, ISeeder> seeders;

    public MigrationRunner(
        IDatabaseConnection connection,
        string? directory = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        this.connection = connection;
        dialect = connection.Driver.Migrations;
        migrationsFolder = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "database"), "migrations");
        this.seeders = seeders ?? new Dictionary<string, ISeeder>(StringComparer.Ordinal);
    }

    public string Create(string name, bool includeDown = false) =>
        MigrationFile.Create(migrationsFolder, name, includeDown);

    public Task<string> StatusAsync(CancellationToken cancellationToken = default) =>
        RunTransactionalAsync(async ct =>
        {
            var files = LoadFiles();
            var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, ct).ConfigureAwait(false);
            Verify(applied, files);
            return FormatStatus(files, applied, batch: null);
        }, cancellationToken);

    public async Task<string> MigrateAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        if (resolved.Pretend)
            return await PretendMigrateAsync(cancellationToken).ConfigureAwait(false);
        var files = LoadFiles();
        var needsSessionLock = false;
        var output = await RunTransactionalAsync(async ct =>
        {
            var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, ct).ConfigureAwait(false);
            Verify(applied, files);
            var pending = files.Skip(applied.Count).ToArray();
            if (pending.Any(file => file.NoTransaction))
            {
                needsSessionLock = true;
                return "";
            }
            if (applied.Count == 0 && !await dialect.IsInitializedAsync(connection, ct).ConfigureAwait(false))
                await dialect.BootstrapAsync(connection, ct).ConfigureAwait(false);
            var batch = NextBatch(applied);
            foreach (var file in pending)
                await ApplyFileAsync(file, batch, ct).ConfigureAwait(false);
            await dialect.VerifyAfterMigrateAsync(connection, resolved.RequireHistoryTriggers, ct).ConfigureAwait(false);
            return FormatStatus(files, applied, batch);
        }, cancellationToken).ConfigureAwait(false);
        return needsSessionLock
            ? await MigrateWithSessionLockAsync(files, resolved, cancellationToken).ConfigureAwait(false)
            : output;
    }

    public Task<string> RollbackAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(Validate(options), resetAll: false, cancellationToken);

    public Task<string> ResetAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(Validate(options), resetAll: true, cancellationToken);

    public async Task<string> RefreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        if (resolved.Pretend)
            return await PretendRefreshAsync(cancellationToken).ConfigureAwait(false);
        var reset = await ResetAsync(resolved, cancellationToken).ConfigureAwait(false);
        var migrated = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        var output = string.IsNullOrEmpty(reset) ? migrated : reset + Environment.NewLine + migrated;
        return await AppendSeedAsync(output, resolved, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> FreshAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        if (resolved.Pretend)
            return FormatPretendMigrate(LoadFiles());
        await WipeAsync(cancellationToken).ConfigureAwait(false);
        var migrated = await MigrateAsync(resolved, cancellationToken).ConfigureAwait(false);
        return await AppendSeedAsync(migrated, resolved, cancellationToken).ConfigureAwait(false);
    }

    public Task<string> WipeAsync(CancellationToken cancellationToken = default) =>
        RunTransactionalAsync(async ct =>
        {
            await dialect.WipeAsync(connection, ct).ConfigureAwait(false);
            return "Wiped";
        }, cancellationToken);

    public Task<string> SeedAsync(MigrationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var resolved = Validate(options);
        return RunTransactionalAsync(async ct =>
        {
            if (!string.IsNullOrWhiteSpace(resolved.SeederClass))
            {
                if (!seeders.TryGetValue(resolved.SeederClass, out var seeder))
                    throw new KeyNotFoundException($"Seeder '{resolved.SeederClass}' is not registered.");
                await seeder.SeedAsync(connection, ct).ConfigureAwait(false);
                return $"Seeded: {resolved.SeederClass}";
            }
            if (seeders.TryGetValue("DatabaseSeeder", out var defaultSeeder))
            {
                await defaultSeeder.SeedAsync(connection, ct).ConfigureAwait(false);
                return "Seeded: DatabaseSeeder";
            }
            await connection.ExecuteFileAsync("seed", cancellationToken: ct).ConfigureAwait(false);
            return "Seeded";
        }, cancellationToken);
    }

    private async Task<string> MigrateWithSessionLockAsync(MigrationFile[] files, MigrationOptions options, CancellationToken cancellationToken)
    {
        var output = "";
        await dialect.WithSessionLockAsync(connection, async ct =>
        {
            var applied = await ReadAppliedAsync(bootstrap: true, files.Length + 1, ct).ConfigureAwait(false);
            Verify(applied, files);
            var batch = NextBatch(applied);
            foreach (var file in files.Skip(applied.Count))
                await ExecuteUnderModeAsync(file.NoTransaction, token => ApplyFileAsync(file, batch, token), ct).ConfigureAwait(false);
            await dialect.VerifyAfterMigrateAsync(connection, options.RequireHistoryTriggers, ct).ConfigureAwait(false);
            output = FormatStatus(files, applied, batch);
        }, cancellationToken).ConfigureAwait(false);
        return output;
    }

    private async Task<string> PretendMigrateAsync(CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        Verify(applied, files);
        return FormatPretendMigrate(files.Skip(applied.Count).ToArray());
    }

    private async Task<string> PretendRefreshAsync(CancellationToken cancellationToken)
    {
        var files = LoadFiles();
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        Verify(applied, files);
        var targets = SelectRollbackTargets(files, applied, step: null, resetAll: true);
        EnsureHasDown(targets);
        var reset = targets.Length == 0 ? "Nothing to rollback." : FormatPretendRollback(targets);
        return reset + Environment.NewLine + FormatPretendMigrate(files);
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
            if (targets.Any(file => file.NoTransaction))
            {
                needsSessionLock = true;
                return "";
            }
            foreach (var file in targets)
                await RevertFileAsync(file, ct).ConfigureAwait(false);
            return FormatRolledBack(targets);
        }, cancellationToken).ConfigureAwait(false);
        return needsSessionLock
            ? await RollbackWithSessionLockAsync(files, options, resetAll, cancellationToken).ConfigureAwait(false)
            : output;
    }

    private async Task<string> PretendRollbackAsync(MigrationFile[] files, MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var targets = await PrepareRollbackAsync(files, options, resetAll, cancellationToken).ConfigureAwait(false);
        return targets.Length == 0 ? "Nothing to rollback." : FormatPretendRollback(targets);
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
                await ExecuteUnderModeAsync(file.NoTransaction, token => RevertFileAsync(file, token), ct).ConfigureAwait(false);
            output = FormatRolledBack(targets);
        }, cancellationToken).ConfigureAwait(false);
        return output;
    }

    private async Task<MigrationFile[]> PrepareRollbackAsync(MigrationFile[] files, MigrationOptions options, bool resetAll, CancellationToken cancellationToken)
    {
        var applied = await ReadAppliedAsync(bootstrap: false, files.Length + 1, cancellationToken).ConfigureAwait(false);
        Verify(applied, files);
        var targets = SelectRollbackTargets(files, applied, options.Step, resetAll);
        EnsureHasDown(targets);
        return targets;
    }

    private async Task ExecuteUnderModeAsync(bool noTransaction, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (noTransaction)
        {
            await action(cancellationToken).ConfigureAwait(false);
            return;
        }
        await connection.WithContextAsync(NewContext(), async _ =>
        {
            await action(cancellationToken).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyFileAsync(MigrationFile file, int batch, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(SqlQuery.Raw(file.UpSql), cancellationToken).ConfigureAwait(false);
        await dialect.RecordAsync(connection, new AppliedMigration(file.Name, file.Checksum, batch), cancellationToken).ConfigureAwait(false);
    }

    private async Task RevertFileAsync(MigrationFile file, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(SqlQuery.Raw(file.DownSql!), cancellationToken).ConfigureAwait(false);
        await dialect.RemoveAsync(connection, file.Name, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureHasDown(MigrationFile[] targets)
    {
        foreach (var file in targets)
        {
            if (!file.HasDown)
                throw new InvalidOperationException($"Migration '{file.Name}' has no Down section.");
        }
    }

    private static string FormatPretendMigrate(MigrationFile[] pending) =>
        pending.Length == 0
            ? "Nothing to migrate."
            : string.Join(Environment.NewLine, pending.Select(file => $"-- [pretend] {file.Name}{Environment.NewLine}{file.UpSql}"));

    private static string FormatPretendRollback(MigrationFile[] targets) =>
        string.Join(Environment.NewLine, targets.Select(file => $"-- [pretend rollback] {file.Name}{Environment.NewLine}{file.DownSql}"));

    private Task<string> RunTransactionalAsync(Func<CancellationToken, Task<string>> work, CancellationToken cancellationToken) =>
        connection.WithContextAsync(NewContext(), async _ =>
        {
            await dialect.AcquireTransactionLockAsync(connection, cancellationToken).ConfigureAwait(false);
            return await work(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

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

    private MigrationFile[] LoadFiles() =>
        Directory.Exists(migrationsFolder)
            ? Directory.GetFiles(migrationsFolder, "*.sql").Order(StringComparer.Ordinal).Select(MigrationFile.Load).ToArray()
            : [];

    private async Task<string> AppendSeedAsync(string output, MigrationOptions options, CancellationToken cancellationToken)
    {
        if (!options.Seed)
            return output;
        var seeded = await SeedAsync(options, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(output) ? seeded : output + Environment.NewLine + seeded;
    }

    private static MigrationFile[] SelectRollbackTargets(MigrationFile[] files, IReadOnlyList<AppliedMigration> applied, int? step, bool resetAll)
    {
        if (applied.Count == 0)
            return [];
        var byName = files.ToDictionary(file => file.Name, StringComparer.Ordinal);
        IEnumerable<AppliedMigration> chosen;
        if (resetAll)
            chosen = applied.Reverse();
        else if (step is { } count)
            chosen = applied.Reverse().Take(count);
        else
        {
            var lastBatch = applied.Max(item => item.Batch);
            chosen = applied.Where(item => item.Batch == lastBatch).Reverse();
        }
        return chosen.Select(item => byName[item.Name]).ToArray();
    }

    private static void Verify(IReadOnlyList<AppliedMigration> applied, MigrationFile[] files)
    {
        for (var i = 0; i < applied.Count; i++)
        {
            if (i >= files.Length || applied[i].Name != files[i].Name || applied[i].Checksum != files[i].Checksum)
                throw new InvalidDataException("Migration drift: " + applied[i].Name);
        }
    }

    private static string FormatStatus(MigrationFile[] files, IReadOnlyList<AppliedMigration> applied, int? batch) =>
        string.Join(Environment.NewLine, files.Select((file, index) =>
            file.Name + " " + (index < applied.Count
                ? applied[index].Batch.ToString(CultureInfo.InvariantCulture)
                : batch?.ToString(CultureInfo.InvariantCulture) ?? "pending")));

    private static string FormatRolledBack(MigrationFile[] targets) =>
        string.Join(Environment.NewLine, targets.Select(file => "Rolled back: " + file.Name));

    private static int NextBatch(IReadOnlyList<AppliedMigration> applied) =>
        (applied.Count > 0 ? applied[^1].Batch : 0) + 1;

    private static MigrationOptions Validate(MigrationOptions? options)
    {
        var resolved = options ?? MigrationOptions.Default;
        resolved.Validate();
        return resolved;
    }

    private static DatabaseSessionContext NewContext() =>
        new("migration", Guid.NewGuid().ToString("N"));
}
