using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Dispatches top-level PostgreSQL statements to SQLite translators and fails closed on unsupported statements.</summary>
internal static class SqliteStatementTranslator
{
    private static readonly FrozenDictionary<Type, (string Construct, string Reason, string Suggestion)> KnownRefusals =
        new Dictionary<Type, (string, string, string)>
        {
            [typeof(CreateTrigStmt)] = ("CREATE TRIGGER",
                "PostgreSQL triggers (especially those calling PL/pgSQL functions) cannot be translated safely to SQLite.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(CreatePolicyStmt)] = ("CREATE POLICY (RLS)",
                "SQLite does not support PostgreSQL Row Level Security policies.",
                "Enforce access rules in application queries or skip with '-- +translate skip sqlite: <reason>'."),
            [typeof(DoStmt)] = ("DO block (PL/pgSQL)",
                "SQLite does not support anonymous procedural DO blocks.",
                "Rewrite as plain SQL statements, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file."),
            [typeof(CreateEnumStmt)] = ("CREATE TYPE / DOMAIN",
                "SQLite does not support custom PostgreSQL types, enums, or domains.",
                "Use TEXT with a CHECK constraint or write a handwritten SQLite migration."),
            [typeof(CompositeTypeStmt)] = ("CREATE TYPE / DOMAIN",
                "SQLite does not support custom PostgreSQL types, enums, or domains.",
                "Use TEXT with a CHECK constraint or write a handwritten SQLite migration."),
            [typeof(CreateDomainStmt)] = ("CREATE TYPE / DOMAIN",
                "SQLite does not support custom PostgreSQL types, enums, or domains.",
                "Use TEXT with a CHECK constraint or write a handwritten SQLite migration."),
            [typeof(CreateRangeStmt)] = ("CREATE TYPE / DOMAIN",
                "SQLite does not support custom PostgreSQL types, enums, or domains.",
                "Use TEXT with a CHECK constraint or write a handwritten SQLite migration."),
            [typeof(CreateSeqStmt)] = ("CREATE SEQUENCE",
                "SQLite does not support standalone sequences.",
                "Use INTEGER PRIMARY KEY AUTOINCREMENT or write a handwritten SQLite migration."),
            [typeof(GrantStmt)] = ("GRANT / ROLE",
                "SQLite does not have database roles or privilege grants.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(GrantRoleStmt)] = ("GRANT / ROLE",
                "SQLite does not have database roles or privilege grants.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(CreateRoleStmt)] = ("GRANT / ROLE",
                "SQLite does not have database roles or privilege grants.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(AlterRoleStmt)] = ("GRANT / ROLE",
                "SQLite does not have database roles or privilege grants.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(AlterDefaultPrivilegesStmt)] = ("GRANT / ROLE",
                "SQLite does not have database roles or privilege grants.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration."),
            [typeof(CreateTableAsStmt)] = ("CREATE TABLE AS / MATERIALIZED VIEW",
                "CREATE TABLE AS and materialized views are not translated automatically to SQLite.",
                "Use CREATE TABLE followed by INSERT INTO ... SELECT, or write a handwritten SQLite migration."),
        }.ToFrozenDictionary();

    internal static SqlFragment Translate(RawStmt rawStmt, SqliteTranslationContext context)
    {
        var unwrapped = rawStmt.Stmt?.Unwrap();
        if (TryTranslateDdl(unwrapped, context, out var sql) || TryTranslateDml(unwrapped, context, out sql))
            return context.OuterConditions.Resolve(sql, context.IsQuery);
        return RejectUnsupported(unwrapped, context);
    }

    private static bool TryTranslateDdl(object? stmt, SqliteTranslationContext context, out SqlFragment sql)
    {
        sql = stmt switch
        {
            CreateStmt create => SqliteDdlTranslator.TranslateCreateTable(create, context),
            AlterTableStmt alter => SqliteAlterTableTranslator.Translate(alter, context),
            IndexStmt index => SqliteIndexAndViewTranslator.TranslateCreateIndex(index, context),
            ViewStmt view => SqliteIndexAndViewTranslator.TranslateCreateView(view, context),
            DropStmt drop => SqliteDdlTranslator.TranslateDrop(drop, context),
            CreateSchemaStmt schema => SqliteDdlTranslator.TranslateCreateSchema(schema, context),
            RenameStmt rename => SqliteDdlTranslator.TranslateRename(rename, context),
            CommentStmt comment => SqliteDdlTranslator.TranslateComment(comment, context),
            _ => null!,
        };
        return sql is not null;
    }

    private static bool TryTranslateDml(object? stmt, SqliteTranslationContext context, out SqlFragment sql)
    {
        sql = stmt switch
        {
            SelectStmt select => SqliteSelectTranslator.TranslateWithOutputTypes(select, context).Sql + ";",
            InsertStmt insert => SqliteInsertTranslator.TranslateInsert(insert, context),
            UpdateStmt update => SqliteDmlTranslator.TranslateUpdate(update, context),
            DeleteStmt delete => SqliteDmlTranslator.TranslateDelete(delete, context),
            _ => null!,
        };
        return sql is not null;
    }

    private static string RejectUnsupported(object? stmt, SqliteTranslationContext context)
    {
        if (stmt is null)
        {
            context.Fail("unknown statement", "Empty or unknown PostgreSQL statement.", "Remove or rewrite the statement.");
            return string.Empty;
        }
        if (stmt is CreateFunctionStmt fn)
        {
            var label = IsSecurityDefiner(fn) ? "CREATE FUNCTION (SECURITY DEFINER)" : "CREATE FUNCTION";
            context.Fail(label, "SQLite does not support PostgreSQL stored functions or PL/pgSQL.",
                "Skip with '-- +translate skip sqlite: <reason>' or move the behavior into application code.");
            return string.Empty;
        }
        if (stmt is CreateExtensionStmt ext)
        {
            context.Fail($"CREATE EXTENSION {ext.Extname}", "SQLite does not support PostgreSQL extensions.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
            return string.Empty;
        }
        if (KnownRefusals.TryGetValue(stmt.GetType(), out var info))
        {
            context.Fail(info.Construct, info.Reason, info.Suggestion);
            return string.Empty;
        }

        context.Fail(stmt.GetType().Name,
            $"PostgreSQL statement '{stmt.GetType().Name}' is not supported by the SQLite translator.",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite file.");
        return string.Empty;
    }

    private static bool IsSecurityDefiner(CreateFunctionStmt fn) =>
        fn.Options.Any(static opt =>
            opt.DefElem is { } def && string.Equals(def.Defname, "security", StringComparison.OrdinalIgnoreCase));
}
