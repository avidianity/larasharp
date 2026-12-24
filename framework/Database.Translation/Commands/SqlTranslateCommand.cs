using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Commands;

/// <summary>Translates PostgreSQL migration and query SQL files into target database dialects.</summary>
[CommandSignature(
    "sql:translate {--from=} {--to=} {--check}",
    "Translate PostgreSQL SQL migrations and queries into other SQL dialects.")]
internal sealed class SqlTranslateCommand(
    SqlTranslator translator,
    SqlTranslationOptions options,
    IHostEnvironment? environment = null) : ConsoleCommand
{
    public override Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var from = string.IsNullOrWhiteSpace(context.Option("from"))
            ? options.SourceDriver
            : context.Option("from")!;
        var targetNames = ResolveTargetNames(context.Option("to"));
        if (targetNames.Length == 0)
        {
            context.Output.Error(
                "No target dialects configured. Pass --to=sqlite (or a comma-separated list such as --to=sqlite,mysql) "
                + "or configure SqlTranslationOptions.Targets in TranslationDatabaseServiceProvider.");
            return Task.FromResult(CommandExitCodes.Failure);
        }

        var checkOnly = context.HasOption("check");
        var rootPath = options.BasePath ?? environment?.ContentRootPath ?? Directory.GetCurrentDirectory();

        SqlTranslationReport report;
        try
        {
            report = translator.TranslateDirectory(rootPath, from, targetNames, checkOnly);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            context.Output.Error(error.Message);
            return Task.FromResult(CommandExitCodes.Failure);
        }

        RenderReport(context, report);
        return Task.FromResult(report.Succeeded ? CommandExitCodes.Success : CommandExitCodes.Failure);
    }

    private string[] ResolveTargetNames(string? optionValue)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
        {
            return optionValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        return options.Targets.Where(static t => !string.IsNullOrWhiteSpace(t)).ToArray();
    }

    private static void RenderReport(ConsoleContext context, SqlTranslationReport report)
    {
        if (report.HasErrors)
        {
            foreach (var diagnostic in report.Diagnostics)
                context.Output.Error(diagnostic.Format());
            context.Output.Error($"Translation failed with {report.Diagnostics.Count} error(s). No files were written.");
            return;
        }

        foreach (var action in report.Actions)
            RenderAction(context, action, report.CheckOnly);

        if (report.CheckOnly)
        {
            if (report.HasDrift)
                context.Output.Error("SQL translation check failed. Run 'sql:translate' to update generated files.");
            else
                context.Output.Info("All generated SQL files are up to date.");
            return;
        }

        var changed = report.Actions.Count(static a => a.Kind is SqlFileActionKind.Created or SqlFileActionKind.Updated or SqlFileActionKind.Deleted);
        var handwritten = report.Actions.Count(static a => a.Kind is SqlFileActionKind.Handwritten or SqlFileActionKind.HandwrittenSourceChanged);
        context.Output.Info($"SQL translation complete ({changed} written/deleted, {handwritten} handwritten preserved).");
    }

    private static void RenderAction(ConsoleContext context, SqlFileAction action, bool checkOnly)
    {
        switch (action.Kind)
        {
            case SqlFileActionKind.Created:
                context.Output.Line(checkOnly ? $"Missing: {action.RelativePath}" : $"Created: {action.RelativePath}");
                break;
            case SqlFileActionKind.Updated:
                context.Output.Line(checkOnly ? $"Out of date: {action.RelativePath}" : $"Updated: {action.RelativePath}");
                break;
            case SqlFileActionKind.Deleted:
                context.Output.Line(checkOnly ? $"Orphaned: {action.RelativePath}" : $"Deleted: {action.RelativePath}");
                break;
            case SqlFileActionKind.Unchanged:
                context.Output.Line($"Unchanged: {action.RelativePath}");
                break;
            case SqlFileActionKind.Handwritten:
                context.Output.Warn($"Handwritten (preserved): {action.RelativePath}");
                break;
            case SqlFileActionKind.HandwrittenSourceChanged:
                context.Output.Warn($"Handwritten (preserved, source changed since generation): {action.RelativePath}");
                break;
        }
    }
}
