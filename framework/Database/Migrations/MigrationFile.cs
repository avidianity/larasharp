using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Parsed SQL migration file supporting optional Up, Down, and NoTransaction directives.</summary>
public sealed record MigrationFile(
    string Name,
    string Checksum,
    string UpSql,
    string? DownSql,
    bool NoTransaction)
{
    internal const string Stamp = "yyyyMMddHHmmss";
    private const string UpDirective = "-- +migrate Up";
    private const string DownDirective = "-- +migrate Down";
    private const string NoTransactionDirective = "-- +migrate NoTransaction";

    public bool HasDown => !string.IsNullOrWhiteSpace(DownSql);

    public static MigrationFile Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var name = Path.GetFileName(path);
        if (name.IndexOf('_', StringComparison.Ordinal) != Stamp.Length ||
            !DateTime.TryParseExact(name.AsSpan(0, Stamp.Length), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw MigrationFailure.MarkSafe(new InvalidDataException($"Migration file '{name}' must be named {Stamp}_name.sql."));
        ValidateName(name[(Stamp.Length + 1)..^4], name);
        var raw = File.ReadAllText(path).ReplaceLineEndings("\n");
        if (string.IsNullOrWhiteSpace(raw))
            throw MigrationFailure.MarkSafe(new ArgumentException($"Migration '{name}' is empty.", nameof(path)));
        var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        return Parse(name, checksum, raw);
    }

    internal static string Create(string folder, string name, bool includeDown)
    {
        ValidateName(name);
        Directory.CreateDirectory(folder);
        var file = new Clock().Now().ToString(Stamp, CultureInfo.InvariantCulture) + "_" + name + ".sql";
        var path = Path.Combine(folder, file);
        using var stream = File.Open(path, FileMode.CreateNew);
        if (includeDown)
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write($"{UpDirective}\n\n{DownDirective}\n");
        }
        return file;
    }

    internal static void ValidateName(string name, string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            var message = fileName is null
                ? "Use letters, digits and underscores."
                : $"Migration file '{fileName}' must use letters, digits and underscores in its name.";
            throw MigrationFailure.MarkSafe(new ArgumentException(message, nameof(name)));
        }
    }

    private static MigrationFile Parse(string name, string checksum, string raw)
    {
        var up = new List<string>();
        var down = new List<string>();
        var inDown = false;
        var hasMarkers = false;
        var noTransaction = false;

        foreach (var line in raw.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Equals(NoTransactionDirective, StringComparison.OrdinalIgnoreCase))
            {
                noTransaction = true;
                continue;
            }
            if (trimmed.Equals(UpDirective, StringComparison.OrdinalIgnoreCase))
            {
                hasMarkers = true;
                inDown = false;
                continue;
            }
            if (trimmed.Equals(DownDirective, StringComparison.OrdinalIgnoreCase))
            {
                hasMarkers = true;
                inDown = true;
                continue;
            }
            (inDown ? down : up).Add(line);
        }

        var upSql = hasMarkers ? string.Join("\n", up).Trim() : raw;
        if (string.IsNullOrWhiteSpace(upSql))
            throw MigrationFailure.MarkSafe(new InvalidDataException($"Migration '{name}' has no Up SQL."));
        var downSql = down.Count > 0 ? string.Join("\n", down).Trim() : null;
        return new(name, checksum, upSql, string.IsNullOrWhiteSpace(downSql) ? null : downSql, noTransaction);
    }
}
