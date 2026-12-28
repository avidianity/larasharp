using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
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
            var driver = RequireInstalled(InstalledDatabaseDrivers.Configured(Definition, root));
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

    private string RequireInstalled(string? raw)
    {
        var (installed, fallback) = InstalledDatabaseDrivers.Discover(Definition);
        var selected = string.IsNullOrWhiteSpace(raw) ? fallback : raw;
        var normalized = selected is null ? "" : DatabaseOptions.NormalizeDriverName(selected);
        if (string.IsNullOrWhiteSpace(normalized) || !installed.Contains(normalized, StringComparer.Ordinal))
        {
            if (installed.Length == 0 || DriverPackages.Find("DB_CONNECTION", normalized) is not null)
                throw SettingsError.UnregisteredDriver("DB_CONNECTION", normalized);
            var label = !string.IsNullOrWhiteSpace(normalized) && DriverName.IsValid(normalized)
                ? $"Database driver '{normalized}'"
                : "DB_CONNECTION";
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"{label} is not registered. Set DB_CONNECTION to one of: {string.Join(", ", installed)}."));
        }
        return normalized;
    }
}
