using Larasharp.Framework.Console;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Writes the migrations of a package into the application.</summary>
internal static class MigrationPublisher
{
    private const string Stamp = "yyyyMMddHHmmss";

    /// <summary>Writes a migration after all others of the folder, unless the folder has it already.</summary>
    /// <param name="context">The command that reports the result.</param>
    /// <param name="root">The folder of the application.</param>
    /// <param name="folder">The folder of the migration below <paramref name="root"/>.</param>
    /// <param name="name">The name of the migration, without its time.</param>
    /// <param name="sql">The text of the migration.</param>
    /// <param name="now">The time in the file name, unless a later migration exists.</param>
    internal static async Task PublishAsync(ConsoleContext context, string root, string folder, string name, string sql, DateTimeOffset now)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        if (Find(path, name) is { } existing)
        {
            context.Output.Info($"The migration already exists: {existing}");
            return;
        }

        var file = $"{StampAfter(path, now)}_{name}.sql";
        await File.WriteAllTextAsync(Path.Combine(path, file), sql, context.CancellationToken).ConfigureAwait(false);
        context.Output.Info($"Created {folder}/{file}");
    }

    /// <summary>Finds the file name of a migration, whatever its time is.</summary>
    internal static string? Find(string path, string name) =>
        Directory.Exists(path) ? Path.GetFileName(Directory.EnumerateFiles(path, $"*_{name}.sql").FirstOrDefault()) : null;

    /// <summary>Two migrations of the same second would run in the order of their names, and not in the order of their creation.</summary>
    private static string StampAfter(string path, DateTimeOffset now)
    {
        var last = Directory.EnumerateFiles(path, "*.sql").Select(Path.GetFileName).Max(StringComparer.Ordinal) ?? "";
        var stamp = now.ToString(Stamp, CultureInfo.InvariantCulture);
        return last.Length > Stamp.Length
            && string.CompareOrdinal(last[..Stamp.Length], stamp) >= 0
            && DateTime.TryParseExact(last[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var latest)
                ? latest.AddSeconds(1).ToString(Stamp, CultureInfo.InvariantCulture)
                : stamp;
    }
}
