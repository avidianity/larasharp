using System.Text;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>
/// Compares the violations in the code with a list in <c>tests/Architecture/Boundaries/Lists/</c>. A list may only shrink: a violation
/// that is not listed fails, and a listed violation that is gone fails too.
/// </summary>
internal static class KnownViolations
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
        var numbered = Number(found);
        var added = numbered.Where(violation => !known.Contains(violation.Key, StringComparer.Ordinal)).ToArray();
        var keys = numbered.Select(static violation => violation.Key).ToHashSet(StringComparer.Ordinal);
        var gone = known.Where(line => !keys.Contains(line)).ToArray();
        var repeated = known.GroupBy(static line => line, StringComparer.Ordinal).Where(static group => group.Count() > 1).Select(static group => group.Key);
        var message = new StringBuilder();
        Append(message, $"New violation. Rule: {rule}\nWhat to do: {fix}", added.Select(static violation => $"{violation.Key}\n    at {violation.Location}"));
        Append(message, $"These violations are gone, thank you. Delete these lines from {list}, so that they cannot come back:", gone);
        Append(message, $"These lines are in {list} more than once. Delete the copies:", repeated);
        return message.ToString();
    }

    /// <summary>Numbers equal violations, so that a second problem in the same place is a new line and not hidden by the first.</summary>
    private static Violation[] Number(IEnumerable<Violation> found) =>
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
}
