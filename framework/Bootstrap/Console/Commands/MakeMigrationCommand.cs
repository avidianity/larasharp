using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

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
        catch (Exception error) when (MigrationFailure.IsSafe(error))
        {
            throw new CommandFailedException(error.Message, error);
        }
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private string ResolveDriver()
    {
        ApplicationOptions? options = null;
        try
        {
            options = Definition.LoadConfiguration(root);
        }
        catch (Exception error) when (InstalledDatabaseDrivers.IsSettingsProblem(error))
        {
        }
        var configured = options is null ? ReadEnvironmentDriver() : options.Settings.Get<DatabaseOptions>().Driver;
        return RequireInstalled(configured);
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

    private string RequireInstalled(string? raw)
    {
        var (installed, fallback) = InstalledDatabaseDrivers.Discover(Definition);
        var selected = string.IsNullOrWhiteSpace(raw) ? fallback : raw;
        var normalized = selected is null ? "" : DatabaseOptions.NormalizeDriverName(selected);
        if (string.IsNullOrWhiteSpace(normalized) || !installed.Contains(normalized, StringComparer.Ordinal))
        {
            var label = !string.IsNullOrWhiteSpace(normalized) && DriverName.IsValid(normalized)
                ? $"Database driver '{normalized}'"
                : "DB_CONNECTION";
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"{label} is not registered. Set DB_CONNECTION to one of: {string.Join(", ", installed)}."));
        }
        return normalized;
    }
}
