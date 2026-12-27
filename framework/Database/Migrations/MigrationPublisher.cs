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

        using var publishing = await LockAsync(root, patience ?? Patience, cancellationToken).ConfigureAwait(false);
        return [.. from files in chosen
                   from migration in files.ListMigrations()
                   select Publish(files, migration.Name, migration.File, root, time.GetUtcNow())];
    }

    /// <summary>Finds the file of a migration, whatever its time is.</summary>
    /// <param name="path">The folder of the migrations.</param>
    /// <param name="name">The name of the migration, without its time.</param>
    internal static string? Find(string path, string name) => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*.sql").Select(static file => Path.GetFileName(file))
            .FirstOrDefault(file => file.AsSpan(file.IndexOf('_', StringComparison.Ordinal) + 1).SequenceEqual($"{name}.sql"))
        : null;

    private static PublishedMigration Publish(PackageSql files, string name, string source, string root, DateTimeOffset now)
    {
        var folder = $"{files.MigrationFolder}/{files.Driver}";
        var path = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        if (Find(path, name) is { } existing)
            return new(folder, existing, IsNew: false);

        MigrationFile.ValidateName(name);
        var file = $"{StampAfter(path, now)}_{name}.sql";

        // 'migrate' can run at the same moment. It ignores the first name, and the second one appears with the whole text.
        var unfinished = Path.Combine(path, $"{name}.sql.tmp");
        File.WriteAllText(unfinished, files.Read(source));
        File.Move(unfinished, Path.Combine(path, file));
        return new(folder, file, IsNew: true);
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
        var folder = Directory.CreateDirectory(Path.Combine(root, "storage", "framework")).FullName;
        return await FileLock.TryAcquireAsync(Path.Combine(folder, "migrations.lock"), patience, cancellationToken).ConfigureAwait(false)
            ?? throw new CommandFailedException("Another command is writing migrations. Try again when it has finished.");
    }
}
