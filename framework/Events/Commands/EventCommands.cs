namespace Larasharp.Framework.Events.Commands;

/// <summary>Handler of <c>event:list</c>. It returns the exit code of the process.</summary>
public static class EventCommands
{
    /// <summary>Lists the listeners, with an optional case-insensitive filter on the name of the event.</summary>
    public static async Task<int> ListAsync(
        EventDispatcher events, string? eventFilter, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(output);
        var filter = string.IsNullOrWhiteSpace(eventFilter) ? null : eventFilter.Trim();
        foreach (var entry in events.Entries)
        {
            if (filter is not null
                && !entry.Event.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && (entry.Event.FullName is null || !entry.Event.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var line = string.Join('\t', entry.Event.FullName, entry.Listener.FullName, FormatMode(entry));
            await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    private static string FormatMode(ListenerEntry entry)
    {
        if (!entry.Queued)
            return entry.AfterCommit ? "after-commit" : "inline";
        return (entry.Connection, entry.Queue) switch
        {
            ({ Length: > 0 } conn, { Length: > 0 } q) => $"queued ({conn}:{q})",
            ({ Length: > 0 } conn, _) => $"queued ({conn})",
            (_, { Length: > 0 } q) => $"queued ({q})",
            _ => "queued",
        };
    }
}
