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
        var configured = values.TryGetValue("DB_CONNECTION", out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim()
            : "pgsql";
        return ValidateRegisteredDriver(configured);
    }

    private Dictionary<string, string> LoadMergedEnvironment()
    {
        var processEnv = ApplicationOptions.ReadProcessEnvironment();
        var target = processEnv.TryGetValue("APP_ENV", out var envTarget) ? envTarget : null;
        var selected = EnvironmentSelection.SelectFile(root, target);
        string? path = null;
        if (File.Exists(selected))
        {
            path = selected;
        }
        else if (!processEnv.ContainsKey("APP_NAME") && target is null or "local")
        {
            var sample = Path.Combine(root, ".env.example");
            if (File.Exists(sample))
                path = sample;
        }
        var merged = path is not null
            ? new Dictionary<string, string>(ApplicationOptions.ReadFileRaw(path), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in processEnv)
            merged[key] = value;
        return merged;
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
