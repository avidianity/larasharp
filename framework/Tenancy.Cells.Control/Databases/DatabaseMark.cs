using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// The last lines of the comment of a database, which say what moves did with it.
/// It is the only text that the owner can change together with the rights, in one transaction and from another database.
/// </summary>
/// <param name="Text">The comment of the operator, which can be empty.</param>
/// <param name="Undone">The moves that are over. They may not close the database any more, however late they come.</param>
/// <param name="Current">The line of the move that is not over, or an empty text.</param>
internal sealed record DatabaseMark(string Text, IReadOnlyList<Guid> Undone, string Current)
{
    private const string Start = "larasharp move ";
    private const string UndoneEnd = ": undone";
    private const string CopyMiddle = ": copy with ";
    private const string Connect = "connect";
    private const string Create = "create";
    private const string Temporary = "temporary";

    /// <summary>Gets the line of the move that is not over, for a message.</summary>
    internal string ShownCurrent => CellText.Clean(Current);

    /// <summary>The move fenced this database.</summary>
    internal static string Fenced(Guid move) => $"{Start}{move:D}: source";

    /// <summary>This database is a complete copy, but the tenant does not use it yet. The rights wait here until it does.</summary>
    internal static string Copied(Guid move, string rights) => $"{Start}{move:D}{CopyMiddle}{rights}";

    internal static bool IsCopy(string current, Guid move) => current.StartsWith($"{Start}{move:D}{CopyMiddle}", StringComparison.Ordinal);

    /// <summary>Writes the rights that the login of a cell needs on its database, as a part of a statement.</summary>
    internal static string WriteRights(bool canCreate, bool canUseTemporary) =>
        $"{Connect}{(canCreate ? $", {Create}" : "")}{(canUseTemporary ? $", {Temporary}" : "")}";

    /// <summary>Gets the rights that wait in the line of a copy, or null for another line.</summary>
    internal static string? FindRights(string current)
    {
        var middle = current.IndexOf(CopyMiddle, StringComparison.Ordinal);
        if (middle < 0)
            return null;
        var rights = current[(middle + CopyMiddle.Length)..].Split(", ");
        return WriteRights(rights.Contains(Create, StringComparer.Ordinal), rights.Contains(Temporary, StringComparer.Ordinal));
    }

    /// <summary>Divides a comment.</summary>
    internal static DatabaseMark Read(string comment)
    {
        var (text, current) = (comment, "");
        List<Guid> undone = [];
        while (true)
        {
            var line = text.LastIndexOf('\n', StringComparison.Ordinal) + 1;
            var last = text[line..];
            if (!last.StartsWith(Start, StringComparison.Ordinal))
                break;
            if (FindUndone(last) is { } move)
                undone.Insert(0, move);
            else if (current.Length == 0 && undone.Count == 0)
                current = last;
            else
                break;
            text = text[..Math.Max(line - 1, 0)];
        }

        return new DatabaseMark(text, undone, current);
    }

    /// <summary>Notes that a move is over. The line of another move stays.</summary>
    internal DatabaseMark End(Guid move) => this with
    {
        Undone = Undone.Contains(move) ? Undone : [.. Undone, move],
        Current = Current == Fenced(move) ? "" : Current,
    };

    /// <summary>Writes the comment.</summary>
    internal string Write()
    {
        IEnumerable<string> lines = [Text, .. Undone.Select(static move => $"{Start}{move:D}{UndoneEnd}"), Current];
        return string.Join('\n', lines.Where(static line => line.Length > 0));
    }

    private static Guid? FindUndone(string line) =>
        line.EndsWith(UndoneEnd, StringComparison.Ordinal) && Guid.TryParseExact(line[Start.Length..^UndoneEnd.Length], "D", out var move) ? move : null;
}
