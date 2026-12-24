using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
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
        var configured = ReadConfiguredDriver(out var hasPostgresHost);
        if (configured is not null)
            return ValidateRegisteredDriver(configured);

        if (InferSingleDriverFolder() is { } inferred)
            return inferred;

        if (hasPostgresHost)
            return "pgsql";

        throw MigrationFailure.MarkSafe(new InvalidOperationException(
            "Cannot determine database driver. Set DB_CONNECTION to one of: pgsql, sqlite."));
    }

    private string? ReadConfiguredDriver(out bool hasPostgresHost)
    {
        hasPostgresHost = false;
        var processDriver = Environment.GetEnvironmentVariable("DB_CONNECTION");
        if (!string.IsNullOrWhiteSpace(processDriver))
            return processDriver.Trim();

        foreach (var path in CandidateEnvFiles())
        {
            if (!File.Exists(path))
                continue;
            var values = ApplicationOptions.ReadFileRaw(path);
            if (values.TryGetValue("DB_CONNECTION", out var driver) && !string.IsNullOrWhiteSpace(driver))
                return driver.Trim();
            if (values.TryGetValue("DB_HOST", out var host) && !string.IsNullOrWhiteSpace(host))
                hasPostgresHost = true;
        }
        return null;
    }

    private IEnumerable<string> CandidateEnvFiles()
    {
        var target = Environment.GetEnvironmentVariable("APP_ENV");
        if (!string.IsNullOrWhiteSpace(target))
        {
            var targeted = Path.Combine(root, ".env." + target.Trim());
            if (File.Exists(targeted))
                yield return targeted;
        }
        yield return Path.Combine(root, ".env");
        yield return Path.Combine(root, ".env.example");
    }

    private string? InferSingleDriverFolder()
    {
        var migrationsRoot = Path.Combine(root, "database", "migrations");
        if (!Directory.Exists(migrationsRoot))
            return null;
        var found = Directory.EnumerateDirectories(migrationsRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(static name => SqlFileCatalog.NormalizeDriver(name, nameof(name)))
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
        var normalized = SqlFileCatalog.NormalizeDriver(raw, "DB_CONNECTION");
        if (!DatabaseCommand.IsRegisteredDriver(normalized))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Database driver '{raw}' is not registered. Set DB_CONNECTION to one of: pgsql, sqlite."));
        }
        return normalized;
    }
}
