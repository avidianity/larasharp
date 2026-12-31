using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteMigrationEdgeCaseTests
{
    [Fact]
    public void DropColumnRemovesDependentIndexesAndConstraintsAndSupportsUpDownUp()
    {
        var outputs = TranslateAll(
            """
            -- +migrate Up
            create table parents (id int primary key);
            create table items (
                id int primary key,
                parent_id int references parents (id),
                tag text,
                code text,
                qty int,
                constraint uq_items_tag unique (tag),
                constraint chk_items_qty check (qty >= 0)
            );
            create index idx_items_tag on items (tag);
            create unique index idx_items_code_uq on items (code);
            create index idx_items_partial on items (id) where tag is not null;
            create index idx_items_expr on items ((lower(tag)));
            -- +migrate Down
            drop table items;
            drop table parents;
            """,
            """
            -- +migrate Up
            alter table items drop column tag;
            alter table items drop column code;
            alter table items drop column qty;
            alter table items drop column parent_id;
            -- +migrate Down
            alter table items add column parent_id int references parents (id);
            alter table items add column qty int check (qty >= 0);
            alter table items add column code text;
            alter table items add column tag text;
            create index idx_items_tag on items (tag);
            """);

        var upPart = outputs[1].RenderedBody!.Split("-- +migrate Down", StringSplitOptions.None)[0];
        Assert.Contains("-- +migrate WithoutForeignKeys", upPart, StringComparison.Ordinal);
        var finalRebuild = upPart.Split("CREATE TABLE \"__larasharp_rebuild_items\"", StringSplitOptions.None)[^1];
        foreach (var dropped in new[] { "idx_items_tag", "idx_items_code_uq", "idx_items_partial", "idx_items_expr", "uq_items_tag", "chk_items_qty" })
            Assert.DoesNotContain(dropped, finalRebuild, StringComparison.Ordinal);
    }

    [Fact]
    public void DropColumnReferencedByChildForeignKeyIsRefused()
    {
        var second = RunAll(
            "create table parents (id int primary key, code int unique); create table children (id int primary key, p_code int references parents (code));",
            "alter table parents drop column code;")[1];

        Assert.False(second.Succeeded);
        Assert.Contains(second.Diagnostics, static d => d.Construct.Contains("DROP COLUMN", StringComparison.Ordinal));
    }

    [Fact]
    public void RenameTableAndColumnFollowConstraintsForeignKeysAndIndexesAcrossRebuild()
    {
        var outputs = TranslateAll(
            """
            create table parents (id int primary key, slug text);
            create table children (
                id int primary key,
                parent_id int references parents (id),
                note text,
                constraint chk_note check (length(note) > 0)
            );
            create index idx_children_note on children (note);
            """,
            """
            alter table parents rename column id to parent_pk;
            alter table parents rename to accounts;
            alter table children rename column note to summary;
            alter table children alter column summary set not null;
            """);

        var sql = outputs[1].RenderedBody!;
        foreach (var expected in new[] { "REFERENCES \"accounts\" (\"parent_pk\")", "CHECK ((LENGTH(\"summary\") > 0))", "ON \"children\" (\"summary\")" })
            Assert.Contains(expected, sql, StringComparison.Ordinal);
    }

    [Fact]
    public void InlineNamedConstraintsArePreservedForDropConstraintAndAddColumnSupportsCheckAndFkDefault()
    {
        var outputs = TranslateAll(
            """
            create table parents (id int primary key);
            create table items (
                id int primary key,
                qty int constraint chk_qty_pos check (qty > 0),
                code text constraint uq_items_code unique
            );
            """,
            """
            alter table items drop constraint chk_qty_pos;
            alter table items drop constraint uq_items_code;
            alter table items add column score int check (score >= 0);
            alter table items add column parent_id int default 1 references parents (id);
            """);

        var sql = outputs[1].RenderedBody!;
        foreach (var expected in new[] { "-- +migrate WithoutForeignKeys", "CHECK ((\"score\" >= 0))", "REFERENCES \"parents\" (\"id\")" })
            Assert.Contains(expected, sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SkippedDropTableAndRenameTableMarkTablesUnknown()
    {
        var outputs = RunAll(
            "create table docs (id int primary key, body text);",
            "-- +translate skip sqlite: custom drop\ndrop table docs;",
            "alter table docs alter column body set not null;");

        Assert.True(outputs[0].Succeeded);
        Assert.True(outputs[1].Succeeded);
        Assert.False(outputs[2].Succeeded);
    }

    [Fact]
    public void SecondCreateUniqueIndexIfNotExistsDoesNotOverwriteCatalogIndex()
    {
        var outputs = TranslateAll("""
            create table items (id int primary key, code text);
            create index idx_code on items (code);
            create unique index if not exists idx_code on items (code);
            alter table items alter column code set not null;
            """);

        var rebuildTail = outputs[0].RenderedBody!.Split("RENAME TO \"items\";", StringSplitOptions.None)[1];
        Assert.Contains("CREATE INDEX \"idx_code\"", rebuildTail, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE UNIQUE INDEX", rebuildTail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create table sqlite_custom (id int primary key);")]
    [InlineData("create table t (id int primary key, sqlite_col int);")]
    [InlineData("create table t (id int primary key); create index sqlite_idx on t (id);")]
    [InlineData("create table t (id int primary key); create view sqlite_v as select id from t;")]
    [InlineData("create table t (id int primary key, a int, \"A\" int);")]
    [InlineData("create table t (id int primary key, a int); alter table t add column \"A\" int;")]
    [InlineData("create table t (id int primary key, a int, b int); alter table t rename column b to \"A\";")]
    [InlineData("create table t (id int primary key, d timestamptz check (d < now()));")]
    [InlineData("create table t (id int primary key, u uuid check (u = gen_random_uuid()));")]
    [InlineData("create table t (id int primary key, d date check (d < current_date));")]
    [InlineData("create table t (id int primary key, r real);")]
    [InlineData("create table t (id int primary key, ts timestamptz(0));")]
    [InlineData("create table t (id int primary key, b boolean); alter table t alter column b type text;")]
    [InlineData("create table t (id int primary key, n bigint); alter table t alter column n type int;")]
    [InlineData("create table t (id int primary key, s text); alter table t alter column s type varchar(5);")]
    [InlineData("create table t (id int primary key, s varchar(10)); alter table t alter column s type varchar(5);")]
    [InlineData("create table t (id int primary key); create view v as select 1 as id union all select * from t;")]
    public void RefusesDisallowedMigrationConstructs(string sql)
    {
        var output = new SqliteTranslationTarget().Translate(
            SqliteTranslationTargetTests.Parse("20260101000001_bad.sql", SqlFileKind.Migration, sql));
        Assert.False(output.Succeeded, $"Expected refusal for: {sql}\nGot: {output.RenderedBody}");
    }

    [Fact]
    public void CoversConversionTableUnificationAndAstRewriteEdgeCases()
    {
        var m1 = TranslateAll(
            """
            create table base (
                id smallint constraint pk_base primary key,
                s varchar(5),
                n int,
                b boolean,
                u uuid,
                j jsonb,
                constraint chk_base check (base.n > 0)
            );
            create table child (
                id int primary key,
                base_id smallint,
                foreign key (base_id) references base (id)
            );
            create index idx_base_expr on base ((base.n + 1)) where base.n > 0;
            """,
            """
            alter table base rename column n to num;
            alter table base rename to root;
            alter table root alter column id type bigint;
            alter table root alter column s type text;
            alter table child drop constraint child_base_id_fkey;
            alter table root drop constraint pk_base;
            """);
        Assert.Contains("ON \"root\" (((\"root\".\"num\" + 1))) WHERE (\"root\".\"num\" > 0);", m1[1].RenderedBody!, StringComparison.Ordinal);

        var skipRename = RunAll(
            "create table a (id int primary key, v int);",
            "-- +translate skip sqlite: manual rename\nalter table a rename to b;",
            "alter table b alter column v set not null;");
        Assert.False(skipRename[2].Succeeded);

        var permissive = new SqliteTranslationTarget(new SqliteTranslationOptions { AllowApproximateNumeric = true, AllowBinaryTextOrder = true });
        var schema = SqliteTranslationTargetTests.Parse("20260101000001_s.sql", SqlFileKind.Migration,
            "create table s (id int primary key, n int, m bigint, d double precision, num numeric, b boolean, t text, bt text collate \"C\", dt date, ts timestamp, tz timestamptz);");
        var okQuery = SqliteTranslationTargetTests.Parse("ok.sql", SqlFileKind.Query, """
            select
                coalesce(null, 'x'),
                coalesce(t, bt),
                coalesce(n, 1.5),
                coalesce(d, 1.5),
                coalesce(num, @p),
                coalesce(dt, ts),
                coalesce(dt, tz),
                coalesce(ts, tz),
                case b when 'true' then 1 else 0 end,
                nullif(1, 2),
                greatest(1, 2),
                least(1, 2),
                current_timestamp,
                current_date,
                current_time,
                '1.5'::numeric,
                12345::varchar(3),
                true::varchar(3),
                'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee'::uuid::varchar(8),
                sum(m) / 2,
                abs(1.5),
                abs(@p)
            from s;
            values (1, 'true'), (2, true);
            select 'true' union all select b from s;
            """);
        var okOut = permissive.TranslateAll([schema, okQuery]);
        Assert.True(okOut[1].Succeeded, string.Join('\n', okOut[1].Diagnostics.Select(static d => d.Format())));

        string[] badQueries =
        [
            "select @p = @q;",
            "select 'a' || 'b' where 1.5 = 'abc';",
            "select '\\xZZ'::bytea;",
            "select '\\x123'::bytea;",
            "select '[1e2]'::jsonb;",
            "select '{\"x\":{\"a\":1,\"a\":2}}'::json;",
            "select 'infinity'::float8;",
            "select id from s where t like 'abc\\';",
            "select id from s where t ilike 'abc\\';",
            "select id from s where n ilike '5';",
            "select abs(t) from s;",
            "select length(n) from s;",
            "select min(b) from s;",
            "select max(b) from s;",
            "select 1.5::text;",
            "insert into s select * from unknown_table;",
            "update s as x set n = 1 returning x.*;",
            "update s as x set n = 1 returning x.n + 1;",
            "select 1, 'a' union all select 'b', 2;",
            "select coalesce(n, true) from s;",
            "select 1 || 2;",
            "select '1.5'::numeric;",
            "select coalesce(num, @p) from s;",
        ];
        var strict = new SqliteTranslationTarget();
        foreach (var q in badQueries)
        {
            var res = strict.TranslateAll([schema, SqliteTranslationTargetTests.Parse("bad.sql", SqlFileKind.Query, q)])[1];
            Assert.False(res.Succeeded, $"Expected refusal for: {q}\nGot: {res.RenderedBody}");
        }
    }

    [Fact]
    public void MultiTableDropOrdersTransitiveForeignKeysTopologically()
    {
        var outputs = TranslateAll(
            """
            create table parent (id int primary key);
            create table child (id int primary key, parent_id int references parent (id));
            create table grandchild (id int primary key, child_id int references child (id));
            """,
            "drop table parent, grandchild, child;");

        var sql = outputs[1].RenderedBody!;
        var grandchildAt = sql.IndexOf("DROP TABLE \"grandchild\";", StringComparison.Ordinal);
        var childAt = sql.IndexOf("DROP TABLE \"child\";", StringComparison.Ordinal);
        var parentAt = sql.IndexOf("DROP TABLE \"parent\";", StringComparison.Ordinal);
        Assert.True(grandchildAt >= 0 && childAt > grandchildAt && parentAt > childAt, $"Unexpected DROP order:\n{sql}");
    }

    private static IReadOnlyList<SqlTargetOutput> TranslateAll(params string[] sqls)
    {
        var outputs = RunAll(sqls);
        Assert.All(outputs, static o => Assert.True(o.Succeeded, string.Join('\n', o.Diagnostics.Select(static d => d.Format()))));
        return outputs;
    }

    private static IReadOnlyList<SqlTargetOutput> RunAll(params string[] sqls)
    {
        var files = sqls.Select((sql, i) =>
            SqliteTranslationTargetTests.Parse($"2026010100000{i + 1}_m{i + 1}.sql", SqlFileKind.Migration, sql)).ToArray();
        return new SqliteTranslationTarget().TranslateAll(files);
    }
}
