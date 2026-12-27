using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Answers the validation rules <c>exists</c> and <c>unique</c> with the comparison rules of the database driver.</summary>
public sealed class DatabaseRuleChecker(IDatabaseConnection connection, IDatabaseManager? manager = null) : IDatabaseRuleChecker
{
    private readonly IDatabaseConnection connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public async ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lookup = ToLookup(query);
        if (UsesAmbientConnection(query.ConnectionName))
            return await AskAsync(connection, lookup, cancellationToken).ConfigureAwait(false);
        if (manager is null)
        {
            throw new InvalidOperationException($"Cannot resolve named database connection '{query.ConnectionName}' without an '{nameof(IDatabaseManager)}'.");
        }

        var target = manager.Connection(query.ConnectionName);
        if (target is not DatabaseConnection concrete)
            return await AskAsync(target, lookup, cancellationToken).ConfigureAwait(false);
        var scoped = concrete.CreateScope();
        await using var lifetime = scoped.ConfigureAwait(false);
        return await AskAsync(scoped, lookup, cancellationToken).ConfigureAwait(false);
    }

    internal static DatabaseLookup ToLookup(DatabaseRuleQuery query)
    {
        List<DatabaseLookupFilter> filters = [];
        if (query.IgnoreValue is not null)
            filters.Add(new(query.IgnoreColumn ?? "id", query.IgnoreValue, Negate: true));
        filters.AddRange((query.Clauses ?? []).Select(ToFilter));
        return new DatabaseLookup(query.Table, query.Column, query.Value, filters) { IsUnique = query.IsUnique };
    }

    private static Task<bool> AskAsync(IDatabaseConnection target, DatabaseLookup lookup, CancellationToken cancellationToken) =>
        target.Driver.ExistsAsync(target.OnWrite(), lookup, cancellationToken);

    private bool UsesAmbientConnection(string? connectionName) =>
        string.IsNullOrWhiteSpace(connectionName)
        || string.Equals(connectionName, connection.Name, StringComparison.Ordinal);

    private static DatabaseLookupFilter ToFilter(DatabaseRuleClause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        return clause.Kind switch
        {
            DatabaseRuleClauseKind.Equals => new(clause.Column, clause.Value),
            DatabaseRuleClauseKind.NotEquals => new(clause.Column, clause.Value, Negate: true),
            DatabaseRuleClauseKind.IsNull => new(clause.Column, null),
            DatabaseRuleClauseKind.IsNotNull => new(clause.Column, null, Negate: true),
            _ => throw new ArgumentOutOfRangeException(nameof(clause), clause.Kind, "Unsupported database rule clause kind."),
        };
    }
}
