using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("make:migration {name} {--down}", "Create a timestamped SQL migration.", Boots = false, SourceOnly = true)]
internal sealed class MakeMigrationCommand(string root) : RuntimeCommand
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
        string? configured;
        try
        {
            configured = Definition.LoadConfiguration(root).Database.Driver;
        }
        catch (Exception error) when (error is FileNotFoundException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            configured = ReadEnvironmentDriver();
        }
        return ValidateRegisteredDriver(configured ?? "pgsql");
    }

    private string? ReadEnvironmentDriver()
    {
        var processEnv = ApplicationOptions.ReadProcessEnvironment();
        if (TryGetNonEmpty(processEnv, "DB_CONNECTION") is { } fromProcess)
            return fromProcess;
        var path = SelectFallbackEnvironmentFile(processEnv);
        return path is null ? null : TryGetNonEmpty(ApplicationOptions.ReadFileRaw(path), "DB_CONNECTION");
    }

    private string? SelectFallbackEnvironmentFile(Dictionary<string, string> processEnv)
    {
        var target = processEnv.TryGetValue("APP_ENV", out var envTarget) ? envTarget : null;
        var selected = EnvironmentSelection.SelectFile(root, target);
        if (File.Exists(selected))
            return selected;
        if (processEnv.ContainsKey("APP_NAME") || target is not (null or "local"))
            return null;
        var sample = Path.Combine(root, ".env.example");
        return File.Exists(sample) ? sample : null;
    }

    private static string? TryGetNonEmpty(IDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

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
