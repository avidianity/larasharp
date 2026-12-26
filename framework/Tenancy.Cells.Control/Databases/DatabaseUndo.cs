namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Removes everything that an unfinished move left, and opens the source again.</summary>
internal static class DatabaseUndo
{
    /// <summary>
    /// The copy goes first, so two databases never work at the same time.
    /// Only a closed source proves that the move came as far as the name of the copy.
    /// Before that, a database with this name belongs to somebody else, and it stops no way back.
    /// The source then gets the note first that the move is over, so a late process of the move cannot close it.
    /// The notes of other moves stay, and so does the line of another move that uses the database now.
    /// </summary>
    internal static async Task RunAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (move, source, target) = (servers.Move, servers.Source, servers.Target);
        var isClosed = false;
        await source.ChangeAsync(async () =>
        {
            var state = await DatabaseState.GetAsync(source, move.Source, cancellationToken).ConfigureAwait(false);
            isClosed = state.Mark.Current == DatabaseMark.Fenced(move.Id);
            if (!isClosed)
                await DatabaseFence.CommentAsync(source, move.Source.Name, state.Mark.End(move.Id), cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        var copy = await DatabaseState.FindAsync(target, move.Target.Name, move.Target.Login, cancellationToken).ConfigureAwait(false);
        if (isClosed || (copy is not null && DatabaseMark.IsCopy(copy.Mark.Current, move.Id)))
        {
            await DatabaseDrop.DropCopyAsync(target, move, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await DatabaseDrop.DropWorkAsync(target, move, cancellationToken).ConfigureAwait(false);
            await DatabaseDrop.DropOwnAsync(target, move.DroppedCopyName, cancellationToken).ConfigureAwait(false);
        }

        if (isClosed)
            await DatabaseFence.OpenAsync(source, move, cancellationToken).ConfigureAwait(false);
    }
}
