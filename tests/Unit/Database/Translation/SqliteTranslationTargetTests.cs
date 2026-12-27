using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteTranslationTargetTests
{
    private readonly SqliteTranslationTarget target = new();

    [Fact]
    public void TranslatesTablesConstraintsIndexesViewsCommentsAndPublicSchema()
    {
        var sql = """
            -- +migrate Up
            create schema if not exists public;
            create table if not exists public.accounts (
                id bigint generated always as identity primary key,
                external_id uuid not null default gen_random_uuid(),
                email text collate "C" not null unique,
                active boolean not null default true,
                score double precision not null default 0.0,
                payload jsonb,
                raw_blob bytea,
                full_label text generated always as (email || '!') stored,
                created_at timestamptz not null default now(),
                check (length(email) > 3)
            );
            comment on table public.accounts is 'Account records';
            create unique index if not exists idx_accounts_lower_email on public.accounts (lower(email)) where active is true;
            create or replace view public.active_accounts as select id, email from public.accounts where active = true;

            -- +migrate Down
            drop view if exists public.active_accounts;
            drop index if exists public.idx_accounts_lower_email;
            drop table if exists public.accounts;
            """;

        var output = TranslateSingle("20260101000001_accounts.sql", SqlFileKind.Migration, sql);
        AssertContainsAll(output,
            "-- +migrate Up",
            "-- +migrate Down",
            "\"id\" INTEGER PRIMARY KEY AUTOINCREMENT",
            "strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')",
            "randomblob(4)",
            "COLLATE BINARY",
            "GENERATED ALWAYS AS",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"idx_accounts_lower_email\" ON \"accounts\" ((LOWER(\"email\"))) WHERE (\"active\" IS 1);",
            "DROP VIEW IF EXISTS \"active_accounts\";",
            "Comment on table omitted");
    }

    [Fact]
    public void TranslatesAlterTableRebuildWithWithoutForeignKeys()
    {
        var m1 = Parse("20260101000001_users.sql", SqlFileKind.Migration,
            "-- +migrate Up\ncreate table users (id bigserial primary key, email text, role text not null default 'member');\ncreate index idx_users_role on users (role);");
        var m2 = Parse("20260101000002_alter_users.sql", SqlFileKind.Migration,
            "-- +migrate Up\nalter table users alter column email set not null;");

        var outputs = target.TranslateAll([m1, m2]);
        AssertSucceeded(outputs[0]);
        AssertContainsAll(outputs[1],
            "-- +migrate WithoutForeignKeys",
            "CREATE TABLE \"__larasharp_rebuild_users\"",
            "INSERT INTO \"__larasharp_rebuild_users\"",
            "DROP TABLE \"users\";",
            "ALTER TABLE \"__larasharp_rebuild_users\" RENAME TO \"users\";",
            "CREATE INDEX \"idx_users_role\" ON \"users\" (\"role\");");
    }

    [Fact]
    public void RefusesRebuildCombinedWithNoTransaction()
    {
        var m1 = Parse("20260101000001_users.sql", SqlFileKind.Migration, "create table users (id bigint primary key, email text);");
        var m2 = Parse("20260101000002_alter.sql", SqlFileKind.Migration,
            "-- +migrate NoTransaction\n-- +migrate Up\nalter table users alter column email set not null;");

        var outputs = target.TranslateAll([m1, m2]);
        Assert.False(outputs[1].Succeeded);
        Assert.Contains(outputs[1].Diagnostics, d => d.Construct.Contains("WithoutForeignKeys + NoTransaction", StringComparison.Ordinal));
    }

    [Fact]
    public void SkipDirectiveOmitsUnsupportedStatementAndKeepsComment()
    {
        var sql = """
            -- +migrate Up
            create table audit_log (id bigint primary key, message text not null);

            -- +translate skip sqlite: triggers are not needed in SQLite unit tests
            create trigger audit_append_only before delete on audit_log
            for each statement execute function prevent_delete();
            """;

        var output = TranslateSingle("20260101000001_audit.sql", SqlFileKind.Migration, sql);
        AssertSucceeded(output);
        Assert.Contains("-- +translate skipped (sqlite): triggers are not needed in SQLite unit tests", output.RenderedBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE TRIGGER", output.RenderedBody!, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertSucceeded(SqlTargetOutput output) =>
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));

    private static void AssertContainsAll(SqlTargetOutput output, params string[] fragments)
    {
        AssertSucceeded(output);
        foreach (var fragment in fragments)
            Assert.Contains(fragment, output.RenderedBody!, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslatesQueriesWithParametersLikeIlikeIntervalGreatestOrderByNullsAndJson()
    {
        var schema = Parse("20260101000001_accounts.sql", SqlFileKind.Migration, """
            -- +migrate Up
            create table accounts (
                id bigint primary key,
                email text collate "C" not null,
                score integer not null,
                meta jsonb,
                created_at timestamptz not null
            );
            """);
        var sql = """
            with recent as (
                select id, email, score, meta, created_at
                from accounts
                where email like 'Admin\_%'
                  and email ilike @search
                  and created_at >= now() - interval '7 days'
            )
            select
                id,
                coalesce(email, 'unknown') as email,
                nullif(score, 0) as non_zero,
                greatest(score, 10, null) as floor_score,
                least(score, 100) as cap_score,
                meta ->> 'tier' as tier,
                count(*) filter (where score > 0) over (partition by meta ->> 'tier') as positive_count
            from recent
            order by score desc, email asc
            limit @limit offset $1;
            """;

        var query = Parse("find_accounts.sql", SqlFileKind.Query, sql);
        var outputs = target.TranslateAll([schema, query]);
        var output = outputs[1];
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        var body = output.RenderedBody!;
        Assert.Contains("GLOB 'Admin_*'", body, StringComparison.Ordinal);
        Assert.Contains("lower(\"email\") LIKE lower(@search) ESCAPE '\\'", body, StringComparison.Ordinal);
        Assert.Contains("strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now', '-7 days')", body, StringComparison.Ordinal);
        Assert.Contains("MAX(coalesce(\"score\", 10, NULL), coalesce(10, \"score\", 10, NULL)", body, StringComparison.Ordinal);
        Assert.Contains("MIN(coalesce(", body, StringComparison.Ordinal);
        Assert.Contains("\"score\" DESC NULLS FIRST, \"email\" ASC NULLS LAST", body, StringComparison.Ordinal);
        Assert.Contains("LIMIT (CASE WHEN @limit IS NULL THEN -1 WHEN typeof(@limit) = 'integer' AND @limit >= 0 THEN @limit ELSE json_extract('{}', ", body, StringComparison.Ordinal);
    }

    [Fact]
    public void NonAsciiTextMovesNoDirectiveAndNoParameter()
    {
        var output = new SqliteTranslationTarget().Translate(Parse("20260101000001_a.sql", SqlFileKind.Migration, """
            -- +migrate Up
            create table prices (id int primary key, unit text not null default 'ééé 🎉 €');
            -- Größe
            -- +translate skip sqlite: only in PostgreSQL
            create extension citext;
            -- +migrate Down
            drop table prices;
            """));

        Assert.Empty(output.Diagnostics.Select(static d => d.Format()));
        Assert.Contains("-- +translate skipped (sqlite): only in PostgreSQL\n\n-- +migrate Down\nDROP TABLE", output.RenderedBody!, StringComparison.Ordinal);

        var query = new SqliteTranslationTarget().Translate(Parse("q.sql", SqlFileKind.Query, "select 'ééé 🎉' as a, @first::int as b, 'ü' as c, @second::text as d;"));
        Assert.Contains("@first", query.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("@second", query.RenderedBody!, StringComparison.Ordinal);
    }

    [Fact]
    public void StarterApplicationMigrationsReportExactUntranslatableConstructs()
    {
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        var migrationsDir = Path.Combine(root, "database", "migrations", "pgsql");
        var files = Directory.EnumerateFiles(migrationsDir, "*.sql").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(4, files.Length);

        var parsed = files.Select(path =>
        {
            var name = Path.GetFileName(path);
            var (file, errors) = PostgresSourceParser.ParseFile(
                $"database/migrations/pgsql/{name}",
                name,
                SqlFileKind.Migration,
                "pgsql",
                File.ReadAllText(path));
            Assert.Empty(errors);
            return file!;
        }).ToArray();

        var outputs = target.TranslateAll(parsed);
        Assert.All(outputs, static o => Assert.False(o.Succeeded));

        // 20260101000000_history.sql: history schema, partition by range, security definer PL/pgSQL functions, regex check, triggers, drop function/schema
        Assert.Contains(outputs[0].Diagnostics, static d => d.Construct.Contains("CREATE SCHEMA 'history'", StringComparison.Ordinal));
        Assert.Contains(outputs[0].Diagnostics, static d => d.Construct.Contains("PARTITION BY", StringComparison.Ordinal));
        Assert.Contains(outputs[0].Diagnostics, static d => d.Construct.Contains("SECURITY DEFINER", StringComparison.Ordinal));
        Assert.Contains(outputs[0].Diagnostics, static d => d.Construct.Contains("CREATE TRIGGER", StringComparison.Ordinal));

        // 20260101000001_jobs.sql: framework schema
        Assert.Contains(outputs[1].Diagnostics, static d => d.Construct.Contains("CREATE SCHEMA 'framework'", StringComparison.Ordinal));
        Assert.Contains(outputs[1].Diagnostics, static d => d.Construct.Contains("schema 'framework'", StringComparison.Ordinal));

        // 20261222000000_jobs_ready_index.sql: framework schema
        Assert.Contains(outputs[2].Diagnostics, static d => d.Construct.Contains("schema 'framework'", StringComparison.Ordinal));
        Assert.Contains(outputs[3].Diagnostics, static d => d.Construct.Contains("UNLOGGED", StringComparison.Ordinal));
    }

    private SqlTargetOutput TranslateSingle(string fileName, SqlFileKind kind, string sql) =>
        target.Translate(Parse(fileName, kind, sql));

    internal static ParsedSqlFile Parse(string fileName, SqlFileKind kind, string sql)
    {
        var folder = kind == SqlFileKind.Migration ? "migrations" : "queries";
        var (parsed, diagnostics) = PostgresSourceParser.ParseFile(
            $"database/{folder}/pgsql/{fileName}", fileName, kind, "pgsql", sql);
        Assert.Empty(diagnostics);
        return parsed!;
    }
}
