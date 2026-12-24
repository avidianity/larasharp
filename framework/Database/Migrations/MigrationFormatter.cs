using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

internal static class MigrationFormatter
{
    internal static void ValidateDestructive(
        IDatabaseConnection connection,
        IDatabaseMigrationDialect dialect,
        string migrationsFolder,
        string queriesFolder,
        IReadOnlyDictionary<string, ISeeder> seeders,
        MigrationFile[] files,
        IReadOnlyList<AppliedMigration>? applied,
        MigrationOptions options)
    {
        if (applied is null)
            ValidateFreshNotEmpty(migrationsFolder, files);
        ValidateFiles(connection, dialect, files, validateDown: false);
        if (applied is not null)
        {
            Verify(applied, files);
            var targets = SelectRollbackTargets(files, applied, step: null, resetAll: true);
            EnsureHasDown(targets);
            ValidateFiles(connection, dialect, targets, validateDown: true);
        }
        ValidateSeed(connection, queriesFolder, seeders, options);
    }

    internal static (string Label, ISeeder? Seeder) ResolveSeeder(
        IReadOnlyDictionary<string, ISeeder> seeders,
        MigrationOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.SeederClass))
        {
            return seeders.TryGetValue(options.SeederClass, out var seeder)
                ? ($"Seeded: {options.SeederClass}", seeder)
                : throw MigrationFailure.MarkSafe(new KeyNotFoundException($"Seeder '{options.SeederClass}' is not registered."));
        }
        return seeders.TryGetValue("DatabaseSeeder", out var defaultSeeder)
            ? ("Seeded: DatabaseSeeder", defaultSeeder)
            : ("Seeded", null);
    }

    internal static void ValidateSeed(
        IDatabaseConnection connection,
        string queriesFolder,
        IReadOnlyDictionary<string, ISeeder> seeders,
        MigrationOptions options)
    {
        if (!options.Seed)
            return;
        if (ResolveSeeder(seeders, options).Seeder is not null)
            return;
        var sql = SqlFileCatalog.Read(queriesFolder, connection.Driver.Name, "seed");
        if (!SqlDialectDirectory.HasExecutableSql(sql))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "SQL seed file 'seed.sql' is empty or contains only comments."));
        }
    }

    internal static void ValidateFreshNotEmpty(string migrationsFolder, MigrationFile[] files)
    {
        if (files.Length == 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Refusing migrate:fresh because no migration files were found in '{migrationsFolder}'. Use db:wipe to empty a database on purpose."));
        }
    }

    internal static void ValidateFiles(
        IDatabaseConnection connection,
        IDatabaseMigrationDialect dialect,
        MigrationFile[] files,
        bool validateDown)
    {
        foreach (var file in files)
        {
            if (file.WithoutForeignKeys && !dialect.SupportsWithoutForeignKeys)
            {
                throw MigrationFailure.MarkSafe(new NotSupportedException(
                    $"Migration '{file.Name}' uses '-- +migrate WithoutForeignKeys', which is not supported by the '{connection.Driver.Name}' database driver."));
            }
            var sql = validateDown ? file.DownSql! : file.UpSql;
            dialect.ValidateMigrationSql(file.Name, sql, file.NoTransaction);
        }
    }

    internal static void EnsureHasDown(MigrationFile[] targets)
    {
        foreach (var file in targets)
        {
            if (!file.HasDown)
                throw MigrationFailure.MarkSafe(new InvalidOperationException($"Migration '{file.Name}' has no Down section."));
        }
    }

    internal static string FormatPretendMigrate(MigrationFile[] pending) =>
        pending.Length == 0
            ? "Nothing to migrate."
            : string.Join(Environment.NewLine, pending.Select(file => FormatPretend("pretend", file, file.UpSql)));

    internal static string FormatPretendRollback(MigrationFile[] targets) =>
        string.Join(Environment.NewLine, targets.Select(file => FormatPretend("pretend rollback", file, file.DownSql!)));

    private static string FormatPretend(string tag, MigrationFile file, string sql)
    {
        if (!file.WithoutForeignKeys)
            return $"-- [{tag}] {file.Name}{Environment.NewLine}{sql}";
        return string.Join(
            Environment.NewLine,
            $"-- [{tag}] {file.Name} (WithoutForeignKeys)",
            "PRAGMA foreign_keys = OFF;",
            "BEGIN TRANSACTION;",
            sql,
            "PRAGMA foreign_key_check;",
            "COMMIT;",
            "PRAGMA foreign_keys = ON;");
    }

    internal static MigrationFile[] SelectRollbackTargets(MigrationFile[] files, IReadOnlyList<AppliedMigration> applied, int? step, bool resetAll)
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

    internal static void Verify(IReadOnlyList<AppliedMigration> applied, MigrationFile[] files)
    {
        for (var i = 0; i < applied.Count; i++)
        {
            if (i >= files.Length || applied[i].Name != files[i].Name || applied[i].Checksum != files[i].Checksum)
                throw MigrationFailure.MarkSafe(new InvalidDataException("Migration drift: " + applied[i].Name));
        }
    }

    internal static string FormatStatus(MigrationFile[] files, IReadOnlyList<AppliedMigration> applied, int? batch) =>
        string.Join(Environment.NewLine, files.Select((file, index) =>
            file.Name + " " + (index < applied.Count
                ? applied[index].Batch.ToString(CultureInfo.InvariantCulture)
                : batch?.ToString(CultureInfo.InvariantCulture) ?? "pending")));

    internal static string FormatRolledBack(MigrationFile[] targets) =>
        string.Join(Environment.NewLine, targets.Select(file => "Rolled back: " + file.Name));

    internal static int NextBatch(IReadOnlyList<AppliedMigration> applied) =>
        (applied.Count > 0 ? applied[^1].Batch : 0) + 1;
}
