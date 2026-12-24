using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

internal static class MigrationFormatter
{
    internal static (string Label, ISeeder? Seeder) ResolveSeeder(
        IReadOnlyDictionary<string, ISeeder> seeders,
        MigrationOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.SeederClass))
        {
            return seeders.TryGetValue(options.SeederClass, out var seeder)
                ? ($"Seeded: {options.SeederClass}", seeder)
                : throw MigrationFailure.MarkSafe(new KeyNotFoundException($"Seeder '{options.SeederClass}' is not registered.{FormatChoices(seeders)}"));
        }
        return seeders.TryGetValue("DatabaseSeeder", out var defaultSeeder)
            ? ("Seeded: DatabaseSeeder", defaultSeeder)
            : ("Seeded", null);
    }

    internal static string FormatChoices(IReadOnlyDictionary<string, ISeeder> seeders) =>
        seeders.Count == 0 ? "" : $" Choose a seeder with --class: {string.Join(", ", seeders.Keys.Order(StringComparer.Ordinal))}.";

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
