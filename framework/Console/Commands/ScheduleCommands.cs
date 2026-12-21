using Larasharp.Framework.Scheduling;
using System.Globalization;

namespace Larasharp.Framework.Console.Commands;

/// <summary>Handlers for <c>schedule:list</c>, <c>schedule:test</c>, and <c>schedule:interrupt</c>.</summary>
public static class ScheduleCommands
{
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
        foreach (var entry in scheduler.List(sortByNext, displayZone))
        {
            var next = entry.Next is { } due
                ? displayZone is null
                    ? due.ToString("u", CultureInfo.InvariantCulture)
                    : due.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
                : "never";
            string[] columns = entry.Description is { Length: > 0 } description
                ? [entry.Expression, entry.Name, next, description]
                : [entry.Expression, entry.Name, next];
            await output.WriteLineAsync(string.Join('\t', columns).AsMemory(), cancellationToken).ConfigureAwait(false);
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
        var run = await scheduler.TestAsync(targetName, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            await error.WriteLineAsync($"Unable to find scheduled job [{targetName}].".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var line = run.Dispatched ? $"Dispatched {run.Name}." : $"Skipped {run.Name}: {run.Reason}.";
        await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        return string.Equals(run.Reason, "dispatch failed", StringComparison.Ordinal) ? 1 : 0;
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
