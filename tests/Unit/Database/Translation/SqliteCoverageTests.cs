using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteCoverageTests
{
    private readonly SqliteTranslationTarget target = new();

    [Fact]
    public void CoversAllSupportedExpressionsOperatorsFunctionsAndSelectClauses()
    {
        var sql = """
            with recursive nums(n) as materialized (
                select 1
                union all
                select n + 1 from nums where n < 3
            ),
            raw as not materialized (
                select
                    1 as a,
                    2.5 as b,
                    null as c,
                    true as t,
                    false as f,
                    current_date as d,
                    current_time as tm,
                    current_timestamp as ts,
                    concat() as empty_c,
                    concat('x', null, 'y') as xy,
                    left('hello', 2) as lf,
                    mod(7, 3) as md,
                    char_length('abc') as cl,
                    substring('abcd', 2, 2) as sub,
                    strpos('abcd', 'bc') as pos,
                    ceil(1.2) as ce,
                    btrim(' hi ') as bt,
                    (-1) as neg,
                    (+1) as pos1,
                    'true'::boolean as cb,
                    '42'::integer as ci,
                    '1.5'::double precision as cr,
                    'abc'::bytea as cbl,
                    'x'::text collate "C" as ccol,
                    case when 1 = 1 then 'yes' else 'no' end as c1,
                    case 1 when 1 then 'one' end as c2
            )
            select distinct
                r.a,
                count(distinct r.a) over w as cnt,
                (select max(n) from nums) as mx
            from raw r
            left join nums n on n.n = r.a
            right join (select 1 as k) s on s.k = r.a
            full outer join (select 1 as m) f on f.m = r.a
            cross join (select 1 as p) c
            natural join (select 1 as a) nat
            inner join (select 1 as a) u using (a)
            where r.a between 0 and 10
              and r.a not between 20 and 30
              and r.a in (1, 2)
              and r.a not in (3, 4)
              and r.a is distinct from r.c
              and r.c is not distinct from null
              and r.t is true
              and r.f is false
              and r.c is not true
              and r.c is not false
              and r.c is unknown
              and r.t is not unknown
              and r.c is null
              and r.a is not null
              and not (r.a = 99)
              and (r.a = 1 or r.a = 2)
              and r.a in (select n from nums)
              and exists (select 1 from nums)
              and 'abc' not like 'Z%'
              and 'abc' not ilike 'z%'
              and r.ts + interval '1 year' > r.ts - interval '2 months'
              and r.ts + interval '3 hours' > r.ts - interval '4 minutes'
              and r.ts + interval '5 seconds' > r.ts
            group by r.a
            having count(*) >= 1
            window w as (partition by r.a order by r.a asc nulls first)
            order by r.a desc nulls last
            offset 0;
            """;

        var output = TranslateQuery(sql);
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains("WITH RECURSIVE", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("LIMIT -1 OFFSET 0", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("RIGHT JOIN", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("FULL OUTER JOIN", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("CROSS JOIN", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("NATURAL INNER JOIN", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("USING (\"a\")", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("WINDOW \"w\" AS", output.RenderedBody!, StringComparison.Ordinal);

        // Table alias with column list, 3-part public column ref, repeated @param + $1 mixed, stars, !=, ~, POSIX collate, CTE on DML
        var extra = TranslateQuery("""
            select *, public.items.*, public.items.id, s.x, (1 != 2), (~1), 'x'::text collate "POSIX", null::boolean, (1, 2), now() + 1
            from public.items
            inner join (select 1) as s(x) on s.x = @id
            where public.items.id = @id and public.items.code = $1 and public.items.name like 'a[b]*?\_%';
            with c as (select 1 as x) insert into t (a) select x from c;
            with c as (select 1 as x) update t set a = 2 where a in (select x from c);
            with c as (select 1 as x) delete from t where a in (select x from c);
            """);
        Assert.True(extra.Succeeded, string.Join('\n', extra.Diagnostics.Select(static d => d.Format())));
    }

    [Fact]
    public void CoversSetOperationsDmlVariantsAndDdlAlterations()
    {
        var setOps = TranslateQuery("select 1 union select 2 intersect select 1 except select 3;");
        Assert.True(setOps.Succeeded, string.Join('\n', setOps.Diagnostics.Select(static d => d.Format())));

        var dml = TranslateQuery("""
            insert into t default values on conflict do nothing;
            insert into t (a, b) values (1, 2) on conflict (a) where a > 0 do update set b = excluded.b where excluded.b > 0 returning a as id;
            update t set a = 2 where a = 1 returning a;
            delete from t where a = 2 returning a;
            """);
        Assert.True(dml.Succeeded, string.Join('\n', dml.Diagnostics.Select(static d => d.Format())));

        var m1 = Parse("20260101000001_base.sql", SqlFileKind.Migration, """
            -- +migrate Up
            create table parent (id bigint primary key, code text unique);
            create table child (
                id bigint primary key,
                parent_id bigint references parent (id) on delete restrict on update cascade deferrable initially deferred,
                alt_id bigint references parent (id) on delete set null on update set default deferrable initially immediate,
                note text null,
                val integer,
                constraint uq_child unique (parent_id, alt_id),
                constraint fk_child foreign key (parent_id) references parent (id) on delete cascade deferrable initially immediate
            );
            create index on child (val desc);
            create table comp_pk (a int, b int, primary key (a, b));
            """);
        var m2 = Parse("20260101000002_alter.sql", SqlFileKind.Migration, """
            -- +migrate Up
            alter table child add column extra text default 'hi';
            alter table child drop column extra;
            alter table child rename column note to summary;
            alter table child alter column val type bigint;
            alter table child alter column summary set default 'n/a';
            alter table child alter column summary drop default;
            alter table child alter column val set not null;
            alter table child alter column val drop not null;
            alter table child add constraint chk_val check (val >= 0);
            alter table child drop constraint chk_val;
            alter table child rename to child_v2;
            drop schema if exists public;
            drop table if exists child_v2, parent;
            """);

        var outputs = target.TranslateAll([m1, m2]);
        Assert.True(outputs[0].Succeeded, string.Join('\n', outputs[0].Diagnostics.Select(static d => d.Format())));
        Assert.True(outputs[1].Succeeded, string.Join('\n', outputs[1].Diagnostics.Select(static d => d.Format())));
        Assert.True(outputs[1].RequiresWithoutForeignKeys);
    }

    [Theory]
    [InlineData("create unlogged table u (id int primary key);")]
    [InlineData("create temp table t (id int primary key);")]
    [InlineData("create table c (id int primary key) inherits (p);")]
    [InlineData("create table c (id int primary key) with (fillfactor = 70);")]
    [InlineData("create table c (id int primary key, s serial);")]
    [InlineData("create table c (id int primary key, u text unique nulls not distinct);")]
    [InlineData("create table c (id int primary key, a int, unique nulls not distinct (a));")]
    [InlineData("create table c (id int primary key deferrable);")]
    [InlineData("create index i on t (a) include (b);")]
    [InlineData("create unique index i on t (a) nulls not distinct;")]
    [InlineData("create index i on t (a) with (fillfactor = 80);")]
    [InlineData("create view v as select 1 with check option;")]
    [InlineData("drop schema history;")]
    [InlineData("drop function f();")]
    [InlineData("alter table t drop column x cascade;")]
    [InlineData("alter table t attach partition p default;")]
    [InlineData("select 1 intersect all select 1;")]
    [InlineData("select 1 order by 1 fetch first 1 row with ties;")]
    [InlineData("select a from t group by distinct a;")]
    [InlineData("select * into new_t from t;")]
    [InlineData("select a from t order by a using <;")]
    [InlineData("select count(*) within group (order by a) from t;")]
    [InlineData("select concat(variadic array['a','b']);")]
    [InlineData("select string_agg(distinct a, ',') from t;")]
    [InlineData("select count(*) over (rows between 1 preceding and current row) from t;")]
    [InlineData("select now() + interval '1 microsecond';")]
    [InlineData("select 'a'::inet;")]
    [InlineData("select 1::public.my_enum;")]
    [InlineData("select my_schema.my_fn(1);")]
    [InlineData("select unknown_pg_fn(1);")]
    [InlineData("insert into t (id) overriding system value values (1);")]
    [InlineData("insert into t (id) values (1) on conflict on constraint pk_t do nothing;")]
    [InlineData("create type mood as enum ('ok');")]
    [InlineData("create sequence s;")]
    [InlineData("grant select on t to reader;")]
    [InlineData("create materialized view mv as select 1;")]
    [InlineData("select (1, 2) is null;")]
    [InlineData("select current_user;")]
    [InlineData("select 1 # 2;")]
    [InlineData("select * from mycat.public.items;")]
    [InlineData("update items set tags[1] = 'x';")]
    [InlineData("insert into items (tags[1]) values ('x');")]
    [InlineData("delete from items returning with (old as o) o.id;")]
    [InlineData("alter view v rename to v2;")]
    [InlineData("alter table items add column u text unique, drop column missing_col;")]
    [InlineData("select 1::pg_catalog.int4::my_ns.custom_t;")]
    [InlineData("insert into t values (default);")]
    [InlineData("select 1 < any (select 1);")]
    [InlineData("select 'a' similar to 'a';")]
    [InlineData("select 1 operator(pg_catalog.+) 2;")]
    [InlineData("select @ 1;")]
    [InlineData("select now() + interval '1 day 2 hours';")]
    [InlineData("select now() + interval 'abc days';")]
    [InlineData("create table p1 partition of parent for values in (1);")]
    [InlineData("create table t of my_type;")]
    [InlineData("create table t (like other_table);")]
    [InlineData("create index i on t (a varchar_pattern_ops);")]
    [InlineData("alter table t rename constraint c1 to c2;")]
    [InlineData("create table t (id int primary key, x text compression lz4);")]
    [InlineData("create table t (id int primary key, x int check (x > 0) no inherit);")]
    public void RefusesAdditionalUnsupportedForms(string sql)
    {
        var output = TranslateQuery(sql);
        Assert.False(output.Succeeded, $"Expected refusal for: {sql}");
        Assert.NotEmpty(output.Diagnostics);
    }

    [Fact]
    public void CoversRebuildAddDropMissingColumnHeaderValidationAndDirectiveErrors()
    {
        // Rebuild with combined ADD COLUMN (non-constant default) + DROP COLUMN + missing column error
        var m1 = Parse("20260101000001_t.sql", SqlFileKind.Migration, "create table t (id bigint primary key, old_col text);");
        var m2 = Parse("20260101000002_rebuild.sql", SqlFileKind.Migration,
            "alter table t add column created_at timestamptz default now(), drop column old_col;");
        var m3 = Parse("20260101000003_missing.sql", SqlFileKind.Migration,
            "alter table t alter column nope set default 'x';");
        var m4 = Parse("20260101000004_unknown.sql", SqlFileKind.Migration,
            "alter table t owner to someone;");
        var outputs = target.TranslateAll([m1, m2, m3, m4]);
        Assert.True(outputs[1].Succeeded);
        Assert.True(outputs[1].RequiresWithoutForeignKeys);
        Assert.False(outputs[2].Succeeded);
        Assert.False(outputs[3].Succeeded);

        // GeneratedFileHeader malformed variants and non-newline render
        var rendered = Larasharp.Framework.Database.Files.GeneratedFileHeader.Render("src.sql", new string('a', 64), "select 1;");
        Assert.NotNull(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(rendered));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse("short"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse("wrong\na\nb\nc\n\nd"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Bad: a\n-- Source-Hash: b\n-- Body-Hash: c\n\nd"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Source: a\n-- Bad: b\n-- Body-Hash: c\n\nd"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Source: a\n-- Source-Hash: b\n-- Bad: c\n\nd"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Source: a\n-- Source-Hash: b\n-- Body-Hash: c\nnonblank\nd"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Source: a\n-- Source-Hash: bad\n-- Body-Hash: bad\n\nbody"));
        Assert.Null(Larasharp.Framework.Database.Files.GeneratedFileHeader.TryParse(
            "-- Generated by Larasharp.Database.Translation. Do not edit.\n-- Source: a\n-- Source-Hash: " + new string('z', 64) + "\n-- Body-Hash: " + new string('0', 64) + "\n\nbody"));

        // ParameterRewriter edge cases: '@' inside string literal, preceded by value, and empty
        Assert.Empty(Larasharp.Framework.Database.Parsing.ParameterRewriter.Rewrite("").NamedParameters);
        Assert.Empty(Larasharp.Framework.Database.Parsing.ParameterRewriter.Rewrite("select 'a@b.com';").NamedParameters);
        Assert.Empty(Larasharp.Framework.Database.Parsing.ParameterRewriter.Rewrite("select x@y;").NamedParameters);

        // DirectiveParser NoTransaction + WithoutForeignKeys conflict
        var (_, conflictErrors) = Larasharp.Framework.Database.Parsing.PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/20260101000000_c.sql",
            "20260101000000_c.sql",
            SqlFileKind.Migration,
            "pgsql",
            "-- +migrate NoTransaction\n-- +migrate WithoutForeignKeys\nselect 1;");
        Assert.NotEmpty(conflictErrors);

        // Invalid skip target name
        var (_, badTargetErrors) = Larasharp.Framework.Database.Parsing.PostgresSourceParser.ParseFile(
            "database/queries/pgsql/q.sql", "q.sql", SqlFileKind.Query, "pgsql",
            "-- +translate skip bad!target: reason\nselect 1;");
        Assert.NotEmpty(badTargetErrors);

        // Case-collision check works on all OSes (Linux, macOS, Windows)
        Assert.Throws<InvalidOperationException>(() =>
            Larasharp.Framework.Database.Files.SqlTranslationWorkspace.EnsureNoCaseCollisions(["Users.sql", "users.sql"], "database/queries/pgsql"));

        // Explicit WithoutForeignKeys in source migration, DML without WHERE, WINDOW refname, DROP SCHEMA public
        var wfk = target.Translate(Parse("20260101000001_wfk.sql", SqlFileKind.Migration,
            "-- +migrate WithoutForeignKeys\n-- +migrate Up\ncreate table w (id int primary key);\ndrop schema public;"));
        Assert.True(wfk.Succeeded);
        Assert.Contains("-- +migrate WithoutForeignKeys", wfk.RenderedBody!, StringComparison.Ordinal);

        var dmlVariants = TranslateQuery("""
            insert into t (a, b) values (1, 2) on conflict (a) do update set b = excluded.b;
            update t set a = 2;
            delete from t;
            select count(*) over w2 from t window w1 as (partition by a), w2 as (w1 order by a);
            select a from t order by a limit 5;
            """);
        Assert.True(dmlVariants.Succeeded, string.Join('\n', dmlVariants.Diagnostics.Select(static d => d.Format())));

        // Skip directive separated from statement by a regular SQL comment, plus plain CREATE VIEW (no OR REPLACE)
        var skipWithComment = target.Translate(Parse("20260101000002_view.sql", SqlFileKind.Migration, """
            -- +migrate Up
            -- +translate skip sqlite: skipped with comment below
            -- explanatory comment
            create extension pgcrypto;
            create view plain_view as select 1 as one;
            """));
        Assert.True(skipWithComment.Succeeded, string.Join('\n', skipWithComment.Diagnostics.Select(static d => d.Format())));

        // Orphaned handwritten file in target directory is preserved when source does not exist
        var orphanDir = Path.Combine(Path.GetTempPath(), "larasharp-orphan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(orphanDir, "database", "queries", "pgsql"));
        Directory.CreateDirectory(Path.Combine(orphanDir, "database", "queries", "sqlite"));
        try
        {
            File.WriteAllText(Path.Combine(orphanDir, "database", "queries", "pgsql", "a.sql"), "select 1;\n");
            File.WriteAllText(Path.Combine(orphanDir, "database", "queries", "sqlite", "handwritten_only.sql"), "-- custom\nselect 2;\n");
            var report = new SqlTranslator([new SqliteTranslationTarget()]).TranslateDirectory(orphanDir, "pgsql", ["sqlite"]);
            Assert.True(report.Succeeded);
            Assert.True(File.Exists(Path.Combine(orphanDir, "database", "queries", "sqlite", "handwritten_only.sql")));
        }
        finally
        {
            Directory.Delete(orphanDir, recursive: true);
        }
    }

    [Fact]
    public void ValidatesTranslatorOptionsServiceExtensionsAndErrorPaths()
    {
        var services = new ServiceCollection();
        services.AddSqlTranslationTarget<FakeMysqlTranslationTarget>();
        using var sp = services.BuildServiceProvider();
        var targets = sp.GetServices<ISqlTranslationTarget>().ToArray();
        Assert.Single(targets);

        var translator = new SqlTranslator([new SqliteTranslationTarget()]);
        Assert.Contains("sqlite", translator.RegisteredTargets);

        var tempDir = Path.Combine(Path.GetTempPath(), "larasharp-err-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, "database", "queries", "pgsql"));
        try
        {
            Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(tempDir, "mysql", ["sqlite"]));
            Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(tempDir, "pgsql", []));
            Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(tempDir, "pgsql", ["pgsql"]));
            Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(tempDir, "pgsql", ["oracle"]));

            File.WriteAllText(Path.Combine(tempDir, "database", "queries", "pgsql", "broken.sql"), "selec from where;");
            var report = translator.TranslateDirectory(tempDir, "pgsql", ["sqlite"]);
            Assert.False(report.Succeeded);
            Assert.True(report.HasErrors);
            Assert.Contains(report.Diagnostics, static d => d.Target == "parser");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private SqlTargetOutput TranslateQuery(string sql) =>
        target.Translate(SqliteTranslationTargetTests.Parse("query.sql", SqlFileKind.Query, sql));

    private static ParsedSqlFile Parse(string fileName, SqlFileKind kind, string sql) =>
        SqliteTranslationTargetTests.Parse(fileName, kind, sql);
}
