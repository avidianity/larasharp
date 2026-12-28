using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Writes the migrations of packages into the application.</summary>
internal static class MigrationPublisher
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Writes each migration after all others of its folder, unless the folder has it already.</summary>
    /// <param name="registered">The files of the packages, in the order in which their tables depend on each other.</param>
    /// <param name="driver">The driver of the application.</param>
    /// <param name="root">The folder of the application.</param>
    /// <param name="time">Gives the time in the file name, unless a later migration exists.</param>
    /// <param name="cancellationToken">Stops the wait for another process.</param>
    /// <param name="patience">How long to wait for another process that publishes, or null for the usual time.</param>
    internal static async Task<IReadOnlyList<PublishedMigration>> PublishAsync(
        IReadOnlyCollection<PackageSql> registered, string driver, string root, TimeProvider time, CancellationToken cancellationToken, TimeSpan? patience = null)
    {
        List<PackageSql> chosen = [];
        foreach (var package in registered.GroupBy(static files => files.Package, StringComparer.Ordinal))
        {
            if (package.LastOrDefault(files => files.Supports(driver)) is { } files)
                chosen.Add(files);
            else if (package.Any(static files => files.IsRequired))
                throw PackageSql.NoFiles(package.Key, driver);
        }

        var migrations = chosen.SelectMany(static files => files.ListMigrations(), static (files, migration) => (Files: files, migration.Name, migration.File)).ToArray();
        var existing = migrations.Select(migration => FindExisting(migration.Files, migration.Name, root)).OfType<PublishedMigration>().ToArray();
        // Without anything to write, the command also works in folders that it may only read.
        if (existing.Length == migrations.Length)
            return existing;

        using var publishing = await LockAsync(root, patience ?? Patience, cancellationToken).ConfigureAwait(false);
        return [.. migrations.Select(migration => FindExisting(migration.Files, migration.Name, root)
            ?? Publish(migration.Files, migration.Name, migration.File, root, time.GetUtcNow()))];
    }

    /// <summary>Finds the file of a migration, whatever its time is.</summary>
    /// <param name="path">The folder of the migrations.</param>
    /// <param name="name">The name of the migration, without its time.</param>
    internal static string? Find(string path, string name) => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*.sql").Select(static file => Path.GetFileName(file))
            .FirstOrDefault(file => file.AsSpan(file.IndexOf('_', StringComparison.Ordinal) + 1).SequenceEqual($"{name}.sql"))
        : null;

    private static string FolderOf(PackageSql files, string root)
    {
        var raw = files.MigrationFolder?.Trim() ?? "";
        var parts = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(static segment => segment != ".").ToArray();
        if (parts.Length == 0 || Path.IsPathRooted(raw) || raw[0] is '/' or '\\' || parts.Contains("..", StringComparer.Ordinal))
            throw SettingsError.Of("MigrationFolder", "must be a relative folder inside the application.");
        var folder = $"{string.Join('/', parts)}/{files.Driver}";
        var fullRoot = Path.GetFullPath(root);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, folder));
        var rootPrefix = fullRoot[^1] == Path.DirectorySeparatorChar ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!fullTarget.StartsWith(rootPrefix, StringComparison.Ordinal))
            throw SettingsError.Of("MigrationFolder", "must be a relative folder inside the application.");
        return folder;
    }

    private static PublishedMigration? FindExisting(PackageSql files, string name, string root)
    {
        var folder = FolderOf(files, root);
        return Find(Path.Combine(root, folder), name) is { } file
            ? new(folder, file, IsNew: false, files.NextStep)
            : null;
    }

    private static PublishedMigration Publish(PackageSql files, string name, string source, string root, DateTimeOffset now)
    {
        MigrationFile.ValidateName(name);
        var folder = FolderOf(files, root);
        var path = Path.Combine(root, folder);
        var text = files.Read(source);
        try
        {
            return new(folder, WriteFile(path, name, text, now), IsNew: true, files.NextStep);
        }
        catch (Exception error) when (WriteRefusal.Is(error))
        {
            throw WriteRefusal.Of(path, error);
        }
    }

    private static string WriteFile(string path, string name, string text, DateTimeOffset now)
    {
        Directory.CreateDirectory(path);
        var file = $"{StampAfter(path, now)}_{name}.sql";

        // 'migrate' can run at the same moment. It ignores the first name, and the second one appears with the whole text.
        var unfinished = Path.Combine(path, $"{name}.sql.tmp");
        File.WriteAllText(unfinished, text);
        File.Move(unfinished, Path.Combine(path, file));
        return file;
    }

    /// <summary>Two migrations of the same second would run in the order of their names, and not in the order of their creation.</summary>
    private static string StampAfter(string path, DateTimeOffset now)
    {
        const string Stamp = MigrationFile.Stamp;
        var last = Directory.EnumerateFiles(path, "*.sql").Select(Path.GetFileName).Max(StringComparer.Ordinal) ?? "";
        var stamp = now.ToString(Stamp, CultureInfo.InvariantCulture);
        return last.Length > Stamp.Length
            && string.CompareOrdinal(last[..Stamp.Length], stamp) >= 0
            && DateTime.TryParseExact(last[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var latest)
                ? latest.AddSeconds(1).ToString(Stamp, CultureInfo.InvariantCulture)
                : stamp;
    }

    /// <summary>Lets one process at a time publish, because two would give the same migration two times and so two files.</summary>
    private static async Task<FileStream> LockAsync(string root, TimeSpan patience, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(root, "storage", "framework");
        FileStream? held;
        try
        {
            Directory.CreateDirectory(folder);
            held = await FileLock.TryAcquireAsync(Path.Combine(folder, "migrations.lock"), patience, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (WriteRefusal.Is(error))
        {
            throw WriteRefusal.Of(folder, error);
        }

        return held ?? throw new CommandFailedException("Another command is writing migrations. Try again when it has finished.");
    }
}
