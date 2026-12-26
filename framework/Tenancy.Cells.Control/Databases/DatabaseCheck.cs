using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Compares the source with its copy.</summary>
internal static class DatabaseCheck
{
    private const int Shown = 10;
    private const int FirstVersionWithRequiredConstraints = 18;

    internal static async Task RunAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (move, source, target) = (servers.Move, servers.Source, servers.Target);
        await DatabaseFence.CloseAsync(source, move.Source, move.Id, cancellationToken).ConfigureAwait(false);
        var copy = await DatabaseState.GetAsync(target, move.Target, cancellationToken).ConfigureAwait(false);
        if (!DatabaseMark.IsCopy(copy.Mark.Current, move.Id))
            throw new TenancyException($"Database '{move.Target.Name}' is not an unused copy of this move.");
        if (copy.IsReachable)
            throw new TenancyException($"The rights on database '{move.Target.Name}' changed after the copy.");
        var hasRequired = Math.Min(source.Server.Version, target.Server.Version) >= FirstVersionWithRequiredConstraints;
        var (before, after) = await DatabaseWindow.UseAsync(source, move.Source, move.Id, async old =>
        {
            var made = await ServerSession.OpenAsync(move.Target.Server, move.Id, cancellationToken).ConfigureAwait(false);
            await using var lifetime = made.ConfigureAwait(false);
            var reads = await Task.WhenAll(
                DatabaseContents.ReadAsync(source, old, move.Source, hasRequired, cancellationToken),
                servers.IsBetweenServers
                    ? DatabaseContents.ReadAsync(target, made, move.Target, hasRequired, cancellationToken)
                    : Task.FromResult(new DatabaseContents([], []))).ConfigureAwait(false);
            var copied = servers.IsBetweenServers ? reads[1] : await DatabaseContents.ReadAsync(target, made, move.Target, hasRequired, cancellationToken).ConfigureAwait(false);
            await DatabaseContents.AcceptPrintsAsync(reads[0], copied, made, cancellationToken).ConfigureAwait(false);
            return (reads[0].Facts, copied.Facts);
        }, cancellationToken).ConfigureAwait(false);
        var differences = Compare(before, after);
        if (differences.Count > 0)
        {
            throw new TenancyException(
                $"The copy '{move.Target.Name}' differs from database '{move.Source.Name}' in: {string.Join("; ", differences.Take(Shown).Select(static name => CellText.Clean(name)))}" +
                (differences.Count > Shown ? $"; and {differences.Count - Shown} more." : "."));
        }
    }

    /// <summary>Names what differs. Changed objects come first, because one new owner changes many rights.</summary>
    internal static List<string> Compare(Dictionary<string, string> before, Dictionary<string, string> after) =>
    [
        .. before.Where(fact => after.TryGetValue(fact.Key, out var copied) && copied != fact.Value).Select(static fact => fact.Key),
        .. before.Keys.Where(name => !after.ContainsKey(name)).Select(static name => $"{name} (missing)"),
        .. after.Keys.Where(name => !before.ContainsKey(name)).Select(static name => $"{name} (added)"),
    ];
}
