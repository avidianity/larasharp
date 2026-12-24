using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Validates migration layout, directives, and seed availability before destructive commands run.</summary>
internal static class MigrationPreflight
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
        ValidateFiles(connection, dialect, files);
        if (applied is not null)
        {
            MigrationFormatter.Verify(applied, files);
            var targets = MigrationFormatter.SelectRollbackTargets(files, applied, step: null, resetAll: true);
            MigrationFormatter.EnsureHasDown(targets);
            ValidateFiles(connection, dialect, targets);
        }
        ValidateSeed(connection, dialect, queriesFolder, seeders, options);
    }

    internal static string? ValidateSeed(
        IDatabaseConnection connection,
        IDatabaseMigrationDialect dialect,
        string queriesFolder,
        IReadOnlyDictionary<string, ISeeder> seeders,
        MigrationOptions options)
    {
        if (!options.Seed)
            return null;
        if (MigrationFormatter.ResolveSeeder(seeders, options).Seeder is not null)
            return null;
        var sql = ReadSeed(connection, queriesFolder, seeders);
        if (!SqlDialectDirectory.HasExecutableSql(sql, dialect.SupportsNestedBlockComments))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "SQL seed file 'seed.sql' is empty or contains only comments."));
        }
        return sql;
    }

    private static string ReadSeed(IDatabaseConnection connection, string queriesFolder, IReadOnlyDictionary<string, ISeeder> seeders)
    {
        try
        {
            return SqlFileCatalog.Read(queriesFolder, connection.Driver.Name, "seed");
        }
        catch (FileNotFoundException error)
        {
            throw MigrationFailure.MarkSafe(new FileNotFoundException(
                $"There is no seeder 'DatabaseSeeder' and no SQL file 'seed.sql'.{MigrationFormatter.FormatChoices(seeders)}", error.FileName, error));
        }
    }

    private static void ValidateFreshNotEmpty(string migrationsFolder, MigrationFile[] files)
    {
        if (files.Length == 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Refusing migrate:fresh because no migration files were found in '{migrationsFolder}'. Use db:wipe to empty a database on purpose."));
        }
    }

    private static void ValidateFiles(
        IDatabaseConnection connection,
        IDatabaseMigrationDialect dialect,
        MigrationFile[] files)
    {
        foreach (var file in files)
        {
            if (file.WithoutForeignKeys && !dialect.SupportsWithoutForeignKeys)
            {
                throw MigrationFailure.MarkSafe(new NotSupportedException(
                    $"Migration '{file.Name}' uses '-- +migrate WithoutForeignKeys', which is not supported by the '{connection.Driver.Name}' database driver."));
            }
        }
    }
}
