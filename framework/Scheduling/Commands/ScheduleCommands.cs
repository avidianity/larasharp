using Larasharp.Framework.Console;
using System.Globalization;

namespace Larasharp.Framework.Scheduling.Commands;

/// <summary>Handlers of the <c>schedule:*</c> commands. Each returns the process exit code: 0 on success and 1 on failure.</summary>
public static class ScheduleCommands
{
    /// <summary>Runs <c>schedule:run</c>: one pass for the current minute.</summary>
    public static Task<int> RunAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken) =>
        RunAsync(scheduler, output, output, cancellationToken);

    internal static async Task<int> RunAsync(Scheduler scheduler, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        using var failures = new ScheduleOutput(TextWriter.Synchronized(error));
        var runs = await scheduler.RunAsync(cancellationToken).ConfigureAwait(false);
        return await WriteRunsAsync(scheduler, output, runs, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>schedule:clear-cache</c>.</summary>
    public static async Task<int> ClearCacheAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var cleared = await scheduler.ClearLocksAsync(cancellationToken).ConfigureAwait(false);
        await WriteLinesAsync(output, "No scheduled overlap locks configured.",
            [.. cleared.Select(static name => $"Cleared overlap lock for {ConsoleText.SingleLine(name)}.")], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>schedule:list</c> with optional sorting by next due time and display time zone conversion.</summary>
    public static async Task<int> ListAsync(
        Scheduler scheduler, bool sortByNext, string? timeZoneId, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        TimeZoneInfo? displayZone = null;
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                displayZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
            }
            catch (TimeZoneNotFoundException)
            {
                await error.WriteLineAsync($"Unknown time zone [{ConsoleText.SingleLine(timeZoneId)}].".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 1;
            }
        }
        foreach (var entry in await scheduler.ListAsync(sortByNext, displayZone, cancellationToken).ConfigureAwait(false))
        {
            var next = entry.Next is { } due
                ? displayZone is null
                    ? due.ToString("u", CultureInfo.InvariantCulture)
                    : due.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
                : "never";
            string?[] columns = [entry.Expression, entry.Name, next, entry.RunsFor, entry.Description];
            await output.WriteLineAsync(string.Join('\t', columns.Where(static column => !string.IsNullOrEmpty(column)).Select(static column => ConsoleText.SingleLine(column!))).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    /// <summary>Runs <c>schedule:test</c> for a named scheduled entry, or for the sole configured entry when omitted.</summary>
    public static async Task<int> TestAsync(
        Scheduler scheduler, string? name, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var targetName = ResolveTargetName(scheduler, name, out var resolutionError);
        if (targetName is null)
        {
            await error.WriteLineAsync(resolutionError!.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        using var failures = new ScheduleOutput(TextWriter.Synchronized(error));
        var runs = await scheduler.TestAsync(targetName, cancellationToken).ConfigureAwait(false);
        if (runs is null)
        {
            await error.WriteLineAsync($"Unable to find scheduled job [{ConsoleText.SingleLine(targetName)}].".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return await WriteRunsAsync(scheduler, output, runs, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>schedule:interrupt</c>.</summary>
    public static async Task<int> InterruptAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        await scheduler.InterruptAsync(cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync("Broadcasting schedule interrupt signal.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> WriteRunsAsync(Scheduler scheduler, TextWriter output, IReadOnlyList<ScheduleRun> runs, CancellationToken cancellationToken)
    {
        var exit = 0;
        if (runs.Count == 0)
            await output.WriteLineAsync("No scheduled jobs are ready to run.".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var run in runs)
        {
            var name = ScheduleOutput.Label(scheduler.DisplayName(run.Name), run.Scope);
            if (run.Reason == Scheduler.FailedReason)
            {
                exit = 1;
                continue;
            }
            var line = run.Dispatched ? $"Dispatched {name}." : $"Skipped {name}: {ConsoleText.SingleLine(run.Reason)}.";
            await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        return exit;
    }

    private static async Task WriteLinesAsync(TextWriter output, string empty, IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        foreach (var line in lines.Count == 0 ? [empty] : lines)
            await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static string? ResolveTargetName(Scheduler scheduler, string? name, out string? error)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            error = null;
            return name.Trim();
        }
        var entries = scheduler.List();
        if (entries.Count == 1)
        {
            error = null;
            return entries[0].Name;
        }
        error = entries.Count == 0
            ? "No scheduled jobs are configured."
            : "Specify --name to select which scheduled job to test.";
        return null;
    }
}
