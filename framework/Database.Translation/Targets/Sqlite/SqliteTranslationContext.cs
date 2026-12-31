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

    internal ParsedSqlFile File { get; } = file;
    internal SqliteSchemaCatalog Catalog { get; } = catalog;
    internal SqliteTranslationOptions Options { get; } = options;
    internal SqliteQueryScope Scope { get; private set; } = new();
    internal int CurrentLine { get; private set; } = 1;
    internal IReadOnlyDictionary<int, string> NamedParameters { get; private set; } = new Dictionary<int, string>();
    internal bool RequiresWithoutForeignKeys { get; set; }
    /// <summary>Whether PostgreSQL may create the constraints of this statement in another order than the statement lists them.</summary>
    internal bool ReordersConstraints { get; set; }
    /// <summary>Gets whether the statement is a <c>SELECT</c>. In <c>UPDATE</c> and <c>DELETE</c>, PostgreSQL reads whole rows of the joined queries.</summary>
    internal bool IsQuery { get; private set; }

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
        IsQuery = statement.RawStmt.Stmt?.Unwrap() is SelectStmt;
    }

    /// <summary>Translates an expression to look at its SQL, without a report of its problems.</summary>
    internal SqlFragment TranslateSilently(Node node) =>
        RunSilently(() => SqliteExpressionTranslator.Translate(node, this).Sql).Result;

    /// <summary>Runs an action without recording diagnostics or mutating refused-operand state.</summary>
    internal (T Result, bool HadDiagnostics) RunSilently<T>(Func<T> action)
    {
        var hasRefusedOperand = Scope.HasRefusedOperand;
        var (count, withoutForeignKeys) = (diagnostics.Count, withoutForeignKeysDiagnostics.Count);
        var result = action();
        var hadDiagnostics = diagnostics.Count > count || withoutForeignKeysDiagnostics.Count > withoutForeignKeys;
        Scope.HasRefusedOperand = hasRefusedOperand;
        diagnostics.RemoveRange(count, diagnostics.Count - count);
        withoutForeignKeysDiagnostics.RemoveRange(withoutForeignKeys, withoutForeignKeysDiagnostics.Count - withoutForeignKeys);
        return (result, hadDiagnostics);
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

    /// <summary>
    /// Translates one node of an expression and remembers whether an operand has a reported problem. Such an operand has an unknown type, so
    /// <see cref="FailType"/> does not report that type again. A query inside the expression has its own scope and starts again.
    /// </summary>
    internal TranslatedExpr TranslateNode(Func<TranslatedExpr> translate)
    {
        var outer = Scope.HasRefusedOperand;
        Scope.HasRefusedOperand = false;
        var result = translate();
        Scope.HasRefusedOperand = outer is null ? null : outer.Value || result.Sql.Has(SqlFacts.Refused);
        return result;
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

    /// <summary>Reports an operand of the wrong type, unless the type is unknown only because the operand has a reported problem.</summary>
    internal void FailType(SqlValueType type, string construct, string reason, string suggestion)
    {
        if (type != SqlValueType.Unknown || Scope.HasRefusedOperand != true)
            Fail(construct, reason, suggestion);
    }

    internal TranslatedExpr FailExprType(SqlValueType type, string construct, string reason, string suggestion)
    {
        FailType(type, construct, reason, suggestion);
        return TranslatedExpr.Refused;
    }

    internal void FailWithoutForeignKeys(string construct, string reason, string suggestion) =>
        withoutForeignKeysDiagnostics.Add(new SqlTranslationDiagnostic(File.RelativePath, CurrentLine, "sqlite", construct, reason, suggestion));

    internal TranslatedExpr FailExpr(string construct, string reason, string suggestion)
    {
        Fail(construct, reason, suggestion);
        return TranslatedExpr.Refused;
    }

    internal bool RejectIf(bool condition, string construct, string reason, string suggestion)
    {
        if (!condition)
            return false;
        Fail(construct, reason, suggestion);
        return true;
    }
}
