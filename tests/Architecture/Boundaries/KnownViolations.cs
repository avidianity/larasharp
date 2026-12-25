using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>
/// Compares the violations in the code with a list in <c>tests/Architecture/Boundaries/Lists/</c>. A list may only shrink: a violation
/// that is not listed fails, and a listed violation that is gone fails too. A problem that
/// moves to another place replaces its line.
/// </summary>
internal static partial class KnownViolations
{
    internal static void Check(string list, string rule, string fix, IEnumerable<Violation> found)
    {
        var path = Path.Combine(Repository.Root, "tests", "Architecture", "Boundaries", "Lists", list + ".txt");
        var problem = Compare(Repository.Relative(path), File.ReadAllLines(path), rule, fix, found);
        if (problem.Length > 0)
            Assert.Fail(problem);
    }

    internal static string Compare(string list, IEnumerable<string> lines, string rule, string fix, IEnumerable<Violation> found)
    {
        var known = lines.Select(static line => line.Trim()).Where(static line => line.Length > 0 && line[0] != '#').ToArray();
        var numbered = NumberEqual(found);
        var added = numbered.Where(violation => !known.Contains(violation.Key, StringComparer.Ordinal)).ToList();
        var keys = numbered.Select(static violation => violation.Key).ToHashSet(StringComparer.Ordinal);
        var gone = known.Where(line => !keys.Contains(line)).Distinct(StringComparer.Ordinal).ToList();
        var moved = TakeMoved(gone, added);
        var repeated = known.GroupBy(static line => line, StringComparer.Ordinal).Where(static group => group.Count() > 1).Select(static group => group.Key);
        var message = new StringBuilder();
        Append(message, $"New violation. Rule: {rule}\nWhat to do: {fix}", added.Select(static violation => $"{violation.Key}\n    at {violation.Location}"));
        Append(message, $"These violations moved. If it is the same problem, replace its line in {list}. If not, fix the new one. Rule: {rule}", moved);
        Append(message, $"These violations are gone, thank you. Delete these lines from {list}, so that they cannot come back:", gone);
        Append(message, $"These lines are in {list} more than once. Delete the copies:", repeated);
        return message.ToString();
    }

    /// <summary>Takes each pair of a gone and a new violation that is the same problem in another place out of both lists.</summary>
    private static List<string> TakeMoved(List<string> gone, List<Violation> added)
    {
        var moved = new List<string>();
        foreach (var old in gone.ToArray())
        {
            if (added.Find(violation => IsMove(old, violation.Key)) is not { } violation)
                continue;
            moved.Add($"moved: replace {old} with {violation.Key}\n    at {violation.Location}");
            gone.Remove(old);
            added.Remove(violation);
        }
        return moved;
    }

    /// <summary>
    /// Compares the parts of two keys. In <c>file | member | problem</c> the problem stays and one other part changes. In a sentence such as
    /// <c>Bootstrap reaches BCrypt through Hashing</c> the third word stays. A key that is only a path keeps the name of its file.
    /// </summary>
    private static bool IsMove(string old, string now)
    {
        var (before, after) = (Split(old), Split(now));
        if (old.Contains(" | ", StringComparison.Ordinal) || !old.Contains(' ', StringComparison.Ordinal))
            return before.Length == after.Length && before[^1] == after[^1] && before.Zip(after).Count(static pair => pair.First != pair.Second) == 1;
        return after.Length > 2 && before.Length > 2 && before[2] == after[2] && (before[0] == after[0] || before[1] == after[1]);
    }

    private static string[] Split(string key)
    {
        var plain = Number().Replace(key, "");
        if (plain.Contains(" | ", StringComparison.Ordinal))
            return plain.Split(" | ");
        return plain.Contains(' ', StringComparison.Ordinal) ? plain.Split(' ') : [Path.GetDirectoryName(plain)!, Path.GetFileName(plain)];
    }

    /// <summary>Numbers equal violations, so that a second problem in the same place is a new line and not hidden by the first.</summary>
    private static Violation[] NumberEqual(IEnumerable<Violation> found) =>
    [
        .. found.GroupBy(static violation => violation.Key, StringComparer.Ordinal)
            .SelectMany(static group => group.Select(static (violation, index) =>
                index == 0 ? violation : violation with { Key = $"{violation.Key} #{index + 1}" }))
            .OrderBy(static violation => violation.Key, StringComparer.Ordinal),
    ];

    private static void Append(StringBuilder message, string title, IEnumerable<string> lines)
    {
        var body = string.Join('\n', lines.Select(static line => "  " + line));
        if (body.Length > 0)
            message.Append('\n').Append(title).Append('\n').Append(body).Append('\n');
    }

    [GeneratedRegex(" #[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
