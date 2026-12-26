using System.Globalization;

namespace Larasharp.Framework.Scheduling.Commands;

/// <summary>Handlers of the <c>schedule:*</c> commands. Each returns the process exit code: 0 on success and 1 on failure.</summary>
public static class ScheduleCommands
{
    /// <summary>Runs <c>schedule:run</c>: one pass for the current minute.</summary>
    public static async Task<int> RunAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var runs = await scheduler.RunAsync(cancellationToken).ConfigureAwait(false);
        await WriteRunsAsync(output, runs, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>schedule:clear-cache</c>.</summary>
    public static async Task<int> ClearCacheAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var cleared = await scheduler.ClearLocksAsync(cancellationToken).ConfigureAwait(false);
        await WriteLinesAsync(output, "No scheduled overlap locks configured.",
            [.. cleared.Select(static name => $"Cleared overlap lock for {name}.")], cancellationToken).ConfigureAwait(false);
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
                await error.WriteLineAsync($"Unknown time zone [{timeZoneId}].".AsMemory(), cancellationToken).ConfigureAwait(false);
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
            await output.WriteLineAsync(string.Join('\t', columns.Where(static column => !string.IsNullOrEmpty(column))).AsMemory(), cancellationToken).ConfigureAwait(false);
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
        var runs = await scheduler.TestAsync(targetName, cancellationToken).ConfigureAwait(false);
        if (runs is null)
        {
            await error.WriteLineAsync($"Unable to find scheduled job [{targetName}].".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        await WriteRunsAsync(output, runs, cancellationToken).ConfigureAwait(false);
        return runs.Any(static run => string.Equals(run.Reason, Scheduler.FailedReason, StringComparison.Ordinal)) ? 1 : 0;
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

    private static Task WriteRunsAsync(TextWriter output, IReadOnlyList<ScheduleRun> runs, CancellationToken cancellationToken) =>
        WriteLinesAsync(output, "No scheduled jobs are ready to run.", [.. runs.Select(static run =>
        {
            var name = run.Scope is null ? run.Name : $"{run.Name} for {run.Scope}";
            return run.Dispatched ? $"Dispatched {name}." : $"Skipped {name}: {run.Reason}.";
        })], cancellationToken);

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
