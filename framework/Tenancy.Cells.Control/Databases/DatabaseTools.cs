using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Runs <c>pg_dump</c> and <c>pg_restore</c>. The password goes only into the environment of the process, which other users cannot read.</summary>
internal sealed partial class DatabaseTools(IProcessFactory processes, ControlSettings settings)
{
    internal const string DumpFolderSetting = "CONTROL_DUMP_FOLDER";
    internal const string ToolFolderSetting = "CONTROL_POSTGRES_TOOLS";
    private const string Dump = "pg_dump";
    private const string Restore = "pg_restore";
    private const int MostJobs = 4;
    private const int ShownErrors = 5;
    private static readonly string Jobs = $"--jobs={Math.Clamp(Environment.ProcessorCount, 1, MostJobs)}";

    /// <summary>Gets the folder that the operator chose for dumps.</summary>
    internal string DumpRoot => settings.FindSecret(DumpFolderSetting)?.Reveal() ?? Path.GetTempPath();

    internal long FreeSpace => Directory.Exists(DumpRoot)
        ? new DriveInfo(Path.GetFullPath(DumpRoot)).AvailableFreeSpace
        : throw new TenancyException($"The folder '{DumpRoot}' of the setting {DumpFolderSetting} does not exist.");

    internal async Task<IReadOnlyList<string>> CheckVersionsAsync(int source, int target, CancellationToken cancellationToken)
    {
        List<string> reasons = [];
        foreach (var tool in (string[])[Dump, Restore])
        {
            var version = await ReadVersionAsync(tool, cancellationToken).ConfigureAwait(false);
            if (version < source || version > target)
                reasons.Add($"{tool} has version {version}, but the servers need {(source == target ? $"{source}" : $"{source} to {target}")}; set {ToolFolderSetting} to the folder of the right version");
        }

        return reasons;
    }

    /// <summary>Writes a dump of all objects and rows. Owners and rights are copied in another way, because the logins differ.</summary>
    internal Task DumpAsync(TenantDatabase database, Guid move, string folder, CancellationToken cancellationToken) => RunAsync(
        Dump, ["--format=directory", Jobs, "--no-owner", "--no-privileges", "--no-password", $"--file={folder}"], database.Server, move, cancellationToken);

    /// <summary>Restores a dump as the login of the cell, so this login owns everything.</summary>
    internal Task RestoreAsync(TenantDatabase database, Guid move, string folder, CancellationToken cancellationToken) => RunAsync(
        Restore,
        ["--exit-on-error", Jobs, "--no-owner", "--no-privileges", "--no-password", $"--role={database.Login}", $"--dbname={database.Name}", folder],
        database.Server,
        move,
        cancellationToken);

    private async Task<int> ReadVersionAsync(string tool, CancellationToken cancellationToken)
    {
        var result = await RunAsync(tool, ["--version"], new Dictionary<string, string?>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
        var version = VersionPattern().Match(result.Output);
        return result.Successful && version.Success
            ? int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture)
            : throw new TenancyException($"{tool} does not tell its version. Set {ToolFolderSetting} to the folder of the PostgreSQL tools.");
    }

    private async Task RunAsync(string tool, string[] arguments, DatabaseConnectionOptions server, Guid move, CancellationToken cancellationToken)
    {
        var password = server.Password.Reveal();
        Dictionary<string, string?> environment = new(StringComparer.Ordinal)
        {
            ["PGHOST"] = server.Host,
            ["PGPORT"] = server.Port.ToString(CultureInfo.InvariantCulture),
            ["PGUSER"] = server.Username,
            ["PGDATABASE"] = server.Database,
            ["PGPASSWORD"] = password,
            ["PGSSLMODE"] = SslModeOf(server.SslMode),
            ["PGAPPNAME"] = ServerSession.NameOf(move),
            ["PGOPTIONS"] = "-c client_connection_check_interval=2000 -c search_path=pg_catalog",
            ["LC_ALL"] = "C",
            ["PGHOSTADDR"] = null,
            ["PGPASSFILE"] = null,
            ["PGSERVICE"] = null,
            ["PGTARGETSESSIONATTRS"] = null,
        };
        var result = await RunAsync(tool, arguments, environment, cancellationToken).ConfigureAwait(false);
        if (result.Failed)
            throw new TenancyException($"{tool} failed with the exit code {result.ExitCode}.{Explain(result.ErrorOutput, password)}");
    }

    /// <summary>Runs a tool to its end. When the caller cancels, it ends the tool with its child processes, and then waits until they are gone.</summary>
    private async Task<IProcessResult> RunAsync(
        string tool, string[] arguments, Dictionary<string, string?> environment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = settings.FindSecret(ToolFolderSetting) is { } folder ? Path.Combine(folder.Reveal(), tool) : tool;
        IInvokedProcess process;
        try
        {
            process = processes.Forever().Quietly().Env(environment).WithArguments(file, arguments).Start();
        }
        catch (Win32Exception error)
        {
            throw new TenancyException($"'{file}' does not start. Install the PostgreSQL client tools, or set {ToolFolderSetting} to their folder.", error);
        }

        var stop = cancellationToken.Register(() => process.Stop());
        await using var lifetime = stop.ConfigureAwait(false);
        var result = await process.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Keeps only the lines in which the tool names an error, because the other lines can contain rows.</summary>
    internal static string Explain(string output, string password)
    {
        var lines = output.Split('\n')
            .Select(static line => ErrorPattern().Match(line))
            .Where(static match => match.Success)
            .Select(static match => match.Groups[1].Value.Trim())
            .Take(ShownErrors)
            .Select(line => CellText.Clean(password.Length > 0 ? line.Replace(password, "***", StringComparison.Ordinal) : line, limit: 1000));
        return string.Concat(lines.Select(static line => $"{Environment.NewLine}- {line}"));
    }

    /// <summary>Translates the mode of the connection into the one that the tools understand.</summary>
    internal static string SslModeOf(string? mode) => mode?.ToUpperInvariant() switch
    {
        "DISABLE" => "disable",
        "ALLOW" => "allow",
        "REQUIRE" => "require",
        "VERIFYCA" => "verify-ca",
        "VERIFYFULL" => "verify-full",
        _ => "prefer",
    };

    [GeneratedRegex(@"\) (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    /// <summary>A failed load names its table. The rest of that line can contain a value of a row.</summary>
    [GeneratedRegex("^pg_(?:dump|restore): (error: .*?COPY failed for table \"[^\"]*\"|error: .*)", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorPattern();
}
