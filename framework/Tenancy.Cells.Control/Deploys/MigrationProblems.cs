using Larasharp.Framework.Tenancy.Migrations;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Collects the problems of many databases, so the same problem in each tenant database is one line.</summary>
internal sealed class MigrationProblems
{
    private const int Shown = 3;
    private readonly Lock guard = new();
    private readonly OrderedDictionary<(string Subject, string Text), List<string>> found = [];

    internal IEnumerable<string> All => found.Select(static problem => $"{problem.Key.Subject} {Join(problem.Value)}: {problem.Key.Text}");

    internal void Add(string owner, MigrationProblem problem) =>
        Add(owner, $"Migration '{problem.Migration}' must not run in", $"{problem.Reason} {problem.WayOut}");

    /// <summary>Adds a reason why nobody knows whether the migrations are safe.</summary>
    internal void AddIncomplete(string owner, string reason) => Add(owner, "The check of the migrations is not complete for", reason);

    private void Add(string owner, string subject, string text)
    {
        lock (guard)
        {
            if (!found.TryGetValue((subject, text), out var owners))
                found.Add((subject, text), owners = []);
            owners.Add(owner);
        }
    }

    private static string Join(List<string> owners) =>
        string.Join(", ", owners.Take(Shown)) + (owners.Count > Shown ? $" and {owners.Count - Shown} more" : "");
}
