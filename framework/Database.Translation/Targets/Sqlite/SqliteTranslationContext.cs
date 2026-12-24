using Larasharp.Framework.Database.Contracts;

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
    internal bool InCheckConstraint { get; set; }
    internal bool InViewDefinition { get; set; }
    internal bool InConditionContext { get; set; }
    internal IReadOnlyList<SqlTranslationDiagnostic> Diagnostics => diagnostics;

    /// <summary>Gets the problems that exist only when SQLite runs the file without foreign keys.</summary>
    internal IReadOnlyList<SqlTranslationDiagnostic> WithoutForeignKeysDiagnostics => withoutForeignKeysDiagnostics;

    internal void BeginStatement(ParsedSqlStatement statement)
    {
        CurrentLine = statement.StartLine;
        NamedParameters = statement.NamedParameters;
        Scope = new SqliteQueryScope();
        ReordersConstraints = false;
    }

    internal SqliteQueryScope PushScope()
    {
        Scope = new SqliteQueryScope(Scope);
        return Scope;
    }

    internal void PopScope() => Scope = Scope.Parent ?? new SqliteQueryScope();

    internal void Fail(string construct, string reason, string suggestion) =>
        Fail(CurrentLine, construct, reason, suggestion);

    internal void Fail(int line, string construct, string reason, string suggestion) =>
        diagnostics.Add(new SqlTranslationDiagnostic(File.RelativePath, line, "sqlite", construct, reason, suggestion));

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
