using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class MakeMigrationCommand(string root) : RuntimeCommand("make:migration {name} {--down}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        string file;
        try
        {
            var driver = ResolveDriver();
            file = MigrationFile.Create(
                Path.Combine(root, "database", "migrations", driver),
                arguments.Get("name")!,
                includeDown: arguments.Has("down"));
        }
        catch (Exception error) when (DatabaseCommand.Describe(error) is { } reason)
        {
            throw new RuntimeCommandException(reason, error);
        }
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private string ResolveDriver()
    {
        var values = LoadMergedEnvironment();
        if (values.Keys.Any(static key => key.StartsWith("DB_", StringComparison.Ordinal)))
        {
            var configured = values.TryGetValue("DB_CONNECTION", out var raw) && !string.IsNullOrWhiteSpace(raw)
                ? raw.Trim()
                : "pgsql";
            return ValidateRegisteredDriver(configured);
        }

        if (InferSingleDriverFolder() is { } inferred)
            return inferred;

        throw MigrationFailure.MarkSafe(new InvalidOperationException(
            "Cannot determine database driver. Set DB_CONNECTION to one of: pgsql, sqlite."));
    }

    private Dictionary<string, string> LoadMergedEnvironment()
    {
        var processEnv = ApplicationOptions.ReadProcessEnvironment();
        var target = processEnv.TryGetValue("APP_ENV", out var envTarget) ? envTarget : null;
        var selected = EnvironmentSelection.SelectFile(root, target);
        var path = File.Exists(selected) ? selected : Path.Combine(root, ".env.example");
        var merged = File.Exists(path)
            ? new Dictionary<string, string>(ApplicationOptions.ReadFileRaw(path), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in processEnv)
            merged[key] = value;
        return merged;
    }

    private string? InferSingleDriverFolder()
    {
        var migrationsRoot = Path.Combine(root, "database", "migrations");
        if (!Directory.Exists(migrationsRoot))
            return null;
        var found = Directory.EnumerateDirectories(migrationsRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(DatabaseOptions.NormalizeDriver)
            .Where(DatabaseCommand.IsRegisteredDriver)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (found.Length == 1)
            return found[0];
        if (found.Length > 1)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "Cannot determine database driver because multiple dialect folders exist under database/migrations. Set DB_CONNECTION to one of: pgsql, sqlite."));
        }
        return null;
    }

    private static string ValidateRegisteredDriver(string raw)
    {
        var normalized = DatabaseOptions.NormalizeDriver(raw);
        if (!DatabaseCommand.IsRegisteredDriver(normalized))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Database driver '{raw}' is not registered. Set DB_CONNECTION to one of: pgsql, sqlite."));
        }
        return normalized;
    }
}
