using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlTranslationRefusedConstructsTests
{
    private readonly SqliteTranslationTarget target = new();

    public static TheoryData<string, string, int, string> RefusedConstructs() => new()
    {
        {
            "PL/pgSQL function",
            "create table items (id int primary key);\ncreate function f() returns int language plpgsql as $$ begin return 1; end; $$;",
            2,
            "CREATE FUNCTION"
        },
        {
            "SECURITY DEFINER function",
            "create function f() returns trigger language plpgsql security definer as $$ begin return null; end; $$;",
            1,
            "SECURITY DEFINER"
        },
        {
            "CREATE TRIGGER",
            "create table items (id int primary key);\ncreate trigger t after insert on items for each row execute function f();",
            2,
            "CREATE TRIGGER"
        },
        {
            "PARTITION BY RANGE",
            "create table events (id bigint not null, occurred_at timestamptz not null) partition by range (occurred_at);",
            1,
            "PARTITION BY"
        },
        {
            "ENABLE ROW LEVEL SECURITY",
            "create table docs (id int primary key);\nalter table docs enable row level security;",
            2,
            "ROW LEVEL SECURITY"
        },
        {
            "CREATE POLICY (RLS)",
            "create policy docs_owner on docs using (true);",
            1,
            "CREATE POLICY"
        },
        {
            "Advisory lock",
            "select pg_advisory_xact_lock(42);",
            1,
            "pg_advisory_xact_lock"
        },
        {
            "FOR UPDATE SKIP LOCKED",
            "select id from jobs\nwhere reserved_at is null\nfor update skip locked;",
            1,
            "FOR UPDATE"
        },
        {
            "CREATE EXTENSION",
            "create extension if not exists pgcrypto;",
            1,
            "CREATE EXTENSION"
        },
        {
            "EXCLUDE constraint",
            "create table bookings (id int primary key, exclude using gist (id with =));",
            1,
            "EXCLUDE constraint"
        },
        {
            "= ANY(@param) in select list",
            "select id = any(@ids) from users;",
            1,
            "ANY"
        },
        {
            "DISTINCT ON without matching ORDER BY",
            "select distinct on (org_id) org_id, id from members order by id;",
            1,
            "DISTINCT ON"
        },
        {
            "Exact numeric/decimal column",
            "create table invoices (id bigint primary key, amount numeric(12, 2) not null);",
            1,
            "numeric/decimal"
        },
        {
            "Non-public schema creation",
            "create schema history;",
            1,
            "CREATE SCHEMA 'history'"
        },
        {
            "Non-public schema-qualified table",
            "select id from framework.jobs;",
            1,
            "schema 'framework'"
        },
        {
            "Dynamic LIKE pattern",
            "select id from users where name like @pattern;",
            1,
            "LIKE (dynamic pattern)"
        },
        {
            "POSIX regex operator",
            "select id from users where email ~ '^[a-z]+$';",
            1,
            "regex operator"
        },
        {
            "JSONB containment operator",
            "select id from docs where meta @> '{\"a\":1}';",
            1,
            "JSONB operator"
        },
        {
            "DELETE ... USING ... RETURNING *",
            "delete from orders using users where orders.user_id = users.id returning *;",
            1,
            "RETURNING *"
        },
        {
            "Data-modifying CTE",
            "with gone as (delete from items returning id) select id from gone;",
            1,
            "data-modifying CTE"
        },
        {
            "LATERAL subquery",
            "select u.id, x.n from users u, lateral (select 1 as n) x;",
            1,
            "LATERAL"
        },
        {
            "Locale collation",
            "create table names (id int primary key, label text collate \"en_US.utf8\" not null);",
            1,
            "COLLATE"
        },
        {
            "DROP TABLE CASCADE",
            "drop table items cascade;",
            1,
            "CASCADE"
        },
        {
            "GIN index",
            "create index items_meta_gin on items using gin (meta);",
            1,
            "USING gin"
        },
        {
            "Unhandled AST field (ON COMMIT)",
            "create table scratch (id int primary key) on commit delete rows;",
            1,
            "CreateStmt.oncommit"
        },
        {
            "ALTER TABLE IF EXISTS on an unknown table",
            "alter table if exists unknown_t add column note text;",
            1,
            "ALTER TABLE IF EXISTS unknown_t"
        },
        {
            "DO block",
            "do $$ begin perform 1; end $$;",
            1,
            "DO block"
        },
        {
            "Array column type",
            "create table tags (id int primary key, labels text[] not null);",
            1,
            "array type"
        },
    };

    [Theory]
    [MemberData(nameof(RefusedConstructs))]
    public void RefusesUnsupportedConstructWithExactLineAndConstruct(
        string _,
        string sql,
        int expectedLine,
        string expectedFragment)
    {
        var (parsed, parseDiagnostics) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/20260101000000_test.sql",
            "20260101000000_test.sql",
            SqlFileKind.Migration,
            "pgsql",
            sql);
        Assert.Empty(parseDiagnostics);
        Assert.NotNull(parsed);

        var output = target.Translate(parsed);
        Assert.False(output.Succeeded);
        Assert.Contains(output.Diagnostics, d =>
            d.Line == expectedLine
            && d.Target == "sqlite"
            && (d.Construct.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase)
                || d.Reason.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ReportsEveryUnsupportedConstructInOneRun()
    {
        var sql = """
            create schema history;
            create extension pgcrypto;
            select pg_advisory_lock(1);
            """;
        var (parsed, parseDiagnostics) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/20260101000000_multi.sql",
            "20260101000000_multi.sql",
            SqlFileKind.Migration,
            "pgsql",
            sql);
        Assert.Empty(parseDiagnostics);

        var output = target.Translate(parsed!);
        Assert.False(output.Succeeded);
        Assert.Equal(3, output.Diagnostics.Count);
        Assert.Equal([1, 2, 3], output.Diagnostics.Select(static d => d.Line).ToArray());
    }

    [Theory]
    [InlineData("-- +translate skip sqlite\nselect 1;", "separated by ':'")]
    [InlineData("-- +translate skip sqlite:   \nselect 1;", "missing a reason")]
    [InlineData("-- +translate unknown sqlite: reason\nselect 1;", "Unsupported translation directive")]
    [InlineData("-- +translate skip sqlite: trailing without statement\n", "not followed by a SQL statement")]
    public void RejectsMalformedOrOrphanedSkipDirectives(string sql, string expectedMessage)
    {
        var (_, diagnostics) = PostgresSourceParser.ParseFile(
            "database/queries/pgsql/bad.sql",
            "bad.sql",
            SqlFileKind.Query,
            "pgsql",
            sql);

        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, d => d.Reason.Contains(expectedMessage, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("alter function f() rename to g;", "function")]
    [InlineData("alter schema app rename to other;", "schema")]
    [InlineData("alter type mood rename to feeling;", "type")]
    [InlineData("alter domain price rename constraint positive to valid;", "domain constraint")]
    [InlineData("alter table t rename constraint positive to valid;", "constraint")]
    [InlineData("alter materialized view totals rename to sums;", "materialized view")]
    [InlineData("alter foreign table f rename to g;", "foreign table")]
    public void RenamingAnythingButATableOrColumnIsRefused(string sql, string type)
    {
        var output = new SqliteTranslationTarget().Translate(SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, sql));

        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal($"RENAME {type}", diagnostic.Construct);
        Assert.Contains($"'{type}'", diagnostic.Reason, StringComparison.Ordinal);
    }
}
