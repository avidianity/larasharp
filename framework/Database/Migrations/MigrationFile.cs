using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Parsed SQL migration file supporting optional Up, Down, NoTransaction, and WithoutForeignKeys directives.</summary>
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
    private const string WithoutForeignKeysDirective = "-- +migrate WithoutForeignKeys";

    public bool WithoutForeignKeys { get; init; }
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

    internal static MigrationFile[] LoadDirectory(string migrationsRoot, string migrationsFolder)
    {
        if (Directory.Exists(migrationsRoot))
        {
            var misplaced = FindSqlFiles(migrationsRoot, SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (misplaced.Length > 0)
            {
                var files = string.Join(", ", misplaced);
                throw MigrationFailure.MarkSafe(new InvalidOperationException(
                    $"Migration files must not be placed directly in '{migrationsRoot}': {files}. Move them to '{migrationsFolder}'."));
            }
            EnsureMatchingFolderCase(migrationsRoot, migrationsFolder);
        }
        if (!Directory.Exists(migrationsFolder))
            return [];
        var nested = Directory.EnumerateDirectories(migrationsFolder)
            .SelectMany(sub => FindSqlFiles(sub, SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(migrationsFolder, file))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (nested.Length > 0)
        {
            var files = string.Join(", ", nested);
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration files must not be placed in nested folders under '{migrationsFolder}': {files}. Move them directly into '{migrationsFolder}'."));
        }
        return FindSqlFiles(migrationsFolder, SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .Select(Load)
            .ToArray();
    }

    internal static bool HasOtherDialectSqlFiles(string migrationsRoot, string migrationsFolder)
    {
        if (!Directory.Exists(migrationsRoot))
            return false;
        var activeName = Path.GetFileName(migrationsFolder);
        return Directory.EnumerateDirectories(migrationsRoot)
            .Where(dir => !string.Equals(Path.GetFileName(dir), activeName, StringComparison.OrdinalIgnoreCase))
            .Any(dir => FindSqlFiles(dir, SearchOption.AllDirectories).Any());
    }

    private static void EnsureMatchingFolderCase(string migrationsRoot, string migrationsFolder)
    {
        var activeName = Path.GetFileName(migrationsFolder);
        var actual = Directory.EnumerateDirectories(migrationsRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .ToArray();
        if (actual.Contains(activeName, StringComparer.Ordinal))
            return;
        var mismatched = actual.FirstOrDefault(name => string.Equals(name, activeName, StringComparison.OrdinalIgnoreCase));
        if (mismatched is not null)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration folder '{mismatched}' differs from active driver '{activeName}' only by case. Rename it to '{activeName}'."));
        }
    }

    private static IEnumerable<string> FindSqlFiles(string directory, SearchOption option) =>
        Directory.EnumerateFiles(directory, "*", option)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase));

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
        var state = new ParseState();

        foreach (var line in raw.Split('\n'))
        {
            if (TryApplyDirective(line.Trim(), ref state))
                continue;
            (state.InDown ? down : up).Add(line);
        }

        if (state.NoTransaction && state.WithoutForeignKeys)
        {
            throw MigrationFailure.MarkSafe(new InvalidDataException(
                $"Migration '{name}' cannot combine '{NoTransactionDirective}' with '{WithoutForeignKeysDirective}'."));
        }

        var upSql = state.HasMarkers ? string.Join("\n", up).Trim() : raw;
        if (string.IsNullOrWhiteSpace(upSql))
            throw MigrationFailure.MarkSafe(new InvalidDataException($"Migration '{name}' has no Up SQL."));
        var downSql = down.Count > 0 ? string.Join("\n", down).Trim() : null;
        return new(name, checksum, upSql, string.IsNullOrWhiteSpace(downSql) ? null : downSql, state.NoTransaction)
        {
            WithoutForeignKeys = state.WithoutForeignKeys,
        };
    }

    private static bool TryApplyDirective(string trimmed, ref ParseState state)
    {
        if (trimmed.Equals(NoTransactionDirective, StringComparison.OrdinalIgnoreCase))
        {
            state.NoTransaction = true;
            return true;
        }
        if (trimmed.Equals(WithoutForeignKeysDirective, StringComparison.OrdinalIgnoreCase))
        {
            state.WithoutForeignKeys = true;
            return true;
        }
        if (trimmed.Equals(UpDirective, StringComparison.OrdinalIgnoreCase))
        {
            state.HasMarkers = true;
            state.InDown = false;
            return true;
        }
        if (trimmed.Equals(DownDirective, StringComparison.OrdinalIgnoreCase))
        {
            state.HasMarkers = true;
            state.InDown = true;
            return true;
        }
        return false;
    }

    private struct ParseState
    {
        public bool InDown;
        public bool HasMarkers;
        public bool NoTransaction;
        public bool WithoutForeignKeys;
    }
}
