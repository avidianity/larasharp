using Larasharp.Framework.Database.Contracts;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>Standalone entry point for running SQL translation from a dedicated tool project.</summary>
public static class SqlTranslation
{
    /// <summary>Parses command-line arguments, runs translation or <c>--check</c>, and returns an exit code (0 on success, 1 on failure).</summary>
    public static async Task<int> RunAsync(
        string[] args,
        Action<SqlTranslationOptions> configure,
        TextWriter? output = null,
        TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configure);

        var stdout = output ?? Console.Out;
        var stderr = error ?? Console.Error;
        var options = new SqlTranslationOptions();
        configure(options);

        if (!TryParseArgs(args, options, out var parsed, out var parseError))
        {
            await stderr.WriteLineAsync(parseError).ConfigureAwait(false);
            return 1;
        }

        if (parsed.TargetNames.Length == 0)
        {
            await stderr.WriteLineAsync("No target dialects configured. Call options.AddTarget(new SqliteTranslationTarget()) or pass --to=sqlite.").ConfigureAwait(false);
            return 1;
        }

        var translator = new SqlTranslator(options.Targets);
        SqlTranslationReport report;
        try
        {
            report = translator.TranslateDirectory(
                parsed.RootPath,
                parsed.SourceDriver,
                parsed.TargetNames,
                parsed.CheckOnly,
                options.SkippedFiles,
                options.DatabasePath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }

        RenderReport(report, stdout, stderr);
        return report.Succeeded ? 0 : 1;
    }

    private static bool TryParseArgs(
        string[] args,
        SqlTranslationOptions options,
        out ParsedArgs parsed,
        out string error)
    {
        var from = options.SourceDriver;
        string? to = null;
        var basePath = options.BasePath;
        var checkOnly = false;

        foreach (var arg in args)
        {
            if (string.Equals(arg, "--check", StringComparison.Ordinal))
                checkOnly = true;
            else if (arg.StartsWith("--from=", StringComparison.Ordinal))
                from = arg["--from=".Length..];
            else if (arg.StartsWith("--to=", StringComparison.Ordinal))
                to = arg["--to=".Length..];
            else if (arg.StartsWith("--base-path=", StringComparison.Ordinal))
                basePath = arg["--base-path=".Length..];
            else
            {
                parsed = default;
                error = $"Unknown option '{arg}'. Supported options: --from=<driver>, --to=<targets>, --check, --base-path=<dir>.";
                return false;
            }
        }

        var targetNames = !string.IsNullOrWhiteSpace(to)
            ? to.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : options.Targets.Select(static t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        parsed = new ParsedArgs(
            string.IsNullOrWhiteSpace(basePath) ? Directory.GetCurrentDirectory() : basePath,
            from,
            targetNames,
            checkOnly);
        error = string.Empty;
        return true;
    }

    private static void RenderReport(SqlTranslationReport report, TextWriter stdout, TextWriter stderr)
    {
        foreach (var warning in report.Warnings)
            stderr.WriteLine($"Warning: {warning}");
        foreach (var note in report.Notes)
            stdout.WriteLine($"Note: {note}");

        if (report.HasErrors)
        {
            foreach (var diagnostic in report.Diagnostics)
                stderr.WriteLine(diagnostic.Format());
            stderr.WriteLine($"Translation failed with {report.Diagnostics.Count.ToString(CultureInfo.InvariantCulture)} error(s). No files were written.");
            return;
        }

        foreach (var action in report.Actions)
            RenderAction(action, report.CheckOnly, stdout, stderr);

        if (report.CheckOnly)
        {
            if (report.HasDrift)
                stderr.WriteLine("SQL translation check failed. Run the translator without --check to update generated files.");
            else
                stdout.WriteLine("All generated SQL files are up to date.");
            return;
        }

        var changed = report.Actions.Count(static a => a.Kind is SqlFileActionKind.Created or SqlFileActionKind.Updated or SqlFileActionKind.Deleted);
        var handwritten = report.Actions.Count(static a => a.Kind is SqlFileActionKind.Handwritten or SqlFileActionKind.HandwrittenSourceChanged);
        var skipped = report.Actions.Count(static a => a.Kind == SqlFileActionKind.Skipped);
        stdout.WriteLine(
            $"SQL translation complete ({changed.ToString(CultureInfo.InvariantCulture)} written/deleted, "
            + $"{handwritten.ToString(CultureInfo.InvariantCulture)} handwritten preserved, "
            + $"{skipped.ToString(CultureInfo.InvariantCulture)} skipped).");
    }

    private static readonly FrozenDictionary<SqlFileActionKind, (string ApplyLabel, string CheckLabel, bool ToStderr)> ActionLabels =
        new Dictionary<SqlFileActionKind, (string, string, bool)>
        {
            [SqlFileActionKind.Created] = ("Created", "Missing", false),
            [SqlFileActionKind.Updated] = ("Updated", "Out of date", false),
            [SqlFileActionKind.Deleted] = ("Deleted", "Orphaned", false),
            [SqlFileActionKind.Unchanged] = ("Unchanged", "Unchanged", false),
            [SqlFileActionKind.Skipped] = ("Skipped", "Skipped", false),
            [SqlFileActionKind.Handwritten] = ("Handwritten (preserved)", "Handwritten (preserved)", true),
            [SqlFileActionKind.HandwrittenSourceChanged] = ("Handwritten (preserved, source changed since generation)", "Handwritten (preserved, source changed since generation)", true),
        }.ToFrozenDictionary();

    private static void RenderAction(SqlFileAction action, bool checkOnly, TextWriter stdout, TextWriter stderr)
    {
        var (applyLabel, checkLabel, toStderr) = ActionLabels[action.Kind];
        var label = checkOnly ? checkLabel : applyLabel;
        (toStderr ? stderr : stdout).WriteLine($"{label}: {action.RelativePath}");
    }

    private readonly record struct ParsedArgs(string RootPath, string SourceDriver, string[] TargetNames, bool CheckOnly);
}
