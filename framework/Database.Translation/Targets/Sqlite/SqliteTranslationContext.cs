using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks diagnostics, schema state, query scope, and options during SQLite translation.</summary>
internal sealed class SqliteTranslationContext(
    ParsedSqlFile file,
    SqliteSchemaCatalog catalog,
    SqliteTranslationOptions options)
{
    private readonly List<SqlTranslationDiagnostic> diagnostics = [];
    private readonly List<SqlTranslationDiagnostic> withoutForeignKeysDiagnostics = [];
    private readonly HashSet<string> guardedColumns = new(StringComparer.Ordinal);

    internal ParsedSqlFile File { get; } = file;
    internal SqliteSchemaCatalog Catalog { get; } = catalog;
    internal SqliteTranslationOptions Options { get; } = options;
    internal SqliteQueryScope Scope { get; private set; } = new();
    internal int CurrentLine { get; private set; } = 1;
    internal IReadOnlyDictionary<int, string> NamedParameters { get; private set; } = new Dictionary<int, string>();
    internal bool RequiresWithoutForeignKeys { get; set; }
    /// <summary>Whether PostgreSQL may create the constraints of this statement in another order than the statement lists them.</summary>
    internal bool ReordersConstraints { get; set; }
    internal bool InCheckConstraint { get; set; }
    internal bool InViewDefinition { get; set; }
    internal bool InConditionContext { get; set; }
    internal SqliteOuterConditions OuterConditions { get; } = new();
    internal IReadOnlyList<SqlTranslationDiagnostic> Diagnostics => diagnostics;

    /// <summary>Gets the problems that exist only when SQLite runs the file without foreign keys.</summary>
    internal IReadOnlyList<SqlTranslationDiagnostic> WithoutForeignKeysDiagnostics => withoutForeignKeysDiagnostics;

    internal void BeginStatement(ParsedSqlStatement statement)
    {
        CurrentLine = statement.StartLine;
        NamedParameters = statement.NamedParameters;
        Scope = new SqliteQueryScope();
        ReordersConstraints = false;
        guardedColumns.Clear();
    }

    /// <summary>Remembers a column of a subquery or view whose expression contains a runtime check.</summary>
    internal void AddGuardedColumn(string alias, string column)
    {
        var name = SqliteIdentifierHelper.QuoteIdentifier(column);
        guardedColumns.Add(name);
        guardedColumns.Add($"{SqliteIdentifierHelper.QuoteIdentifier(alias)}.{name}");
    }

    /// <summary>Whether evaluating the SQL can raise an error on purpose.</summary>
    internal bool IsGuarded(string sql) => SqliteRuntimeGuard.IsGuarded(sql) || guardedColumns.Any(c => sql.Contains(c, StringComparison.Ordinal));

    /// <summary>Whether evaluating the SQL can raise an error on purpose that depends on the values of a row.</summary>
    internal bool IsRowGuarded(string sql) => SqliteRuntimeGuard.IsRowGuarded(sql) || guardedColumns.Any(c => sql.Contains(c, StringComparison.Ordinal));

    /// <summary>Whether evaluating the SQL can raise an error that PostgreSQL raises too.</summary>
    internal bool FailsInPostgres(string sql) =>
        SqliteRuntimeGuard.FailsInPostgres(sql) || (!SqliteRuntimeGuard.IsRowGuarded(sql) && IsRowGuarded(sql));

    /// <summary>Translates an expression to look at its SQL, without a report of its problems.</summary>
    internal string TranslateSilently(Node node)
    {
        var (count, withoutForeignKeys) = (diagnostics.Count, withoutForeignKeysDiagnostics.Count);
        var sql = SqliteExpressionTranslator.Translate(node, this).Sql;
        diagnostics.RemoveRange(count, diagnostics.Count - count);
        withoutForeignKeysDiagnostics.RemoveRange(withoutForeignKeys, withoutForeignKeysDiagnostics.Count - withoutForeignKeys);
        return sql;
    }

    /// <summary>Translates a query that sees no table, column or CTE of the current one.</summary>
    internal T RunInOwnScope<T>(Func<T> translate)
    {
        var previous = Scope;
        Scope = new SqliteQueryScope();
        try { return translate(); }
        finally { Scope = previous; }
    }

    internal SqliteQueryScope PushScope()
    {
        Scope = new SqliteQueryScope(Scope);
        return Scope;
    }

    internal void PopScope() => Scope = Scope.Parent ?? new SqliteQueryScope();

    internal void Fail(string construct, string reason, string suggestion) =>
        Fail(CurrentLine, construct, reason, suggestion);

    /// <summary>Reports a problem once for each line, because one statement can repeat it many times.</summary>
    internal void Fail(int line, string construct, string reason, string suggestion)
    {
        var diagnostic = new SqlTranslationDiagnostic(File.RelativePath, line, "sqlite", construct, reason, suggestion);
        if (!diagnostics.Contains(diagnostic))
            diagnostics.Add(diagnostic);
    }

    internal void FailWithoutForeignKeys(string construct, string reason, string suggestion) =>
        withoutForeignKeysDiagnostics.Add(new SqlTranslationDiagnostic(File.RelativePath, CurrentLine, "sqlite", construct, reason, suggestion));

    internal TranslatedExpr FailExpr(string construct, string reason, string suggestion)
    {
        Fail(construct, reason, suggestion);
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }

    internal bool RejectIf(bool condition, string construct, string reason, string suggestion)
    {
        if (!condition)
            return false;
        Fail(construct, reason, suggestion);
        return true;
    }
}
