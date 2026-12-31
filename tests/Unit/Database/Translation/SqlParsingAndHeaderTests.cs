using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Files;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlParsingAndHeaderTests
{
    [Fact]
    public void GeneratedFileHeaderParsesValidAndRejectsMalformedHeaders()
    {
        var sourceHash = GeneratedFileHeader.Hash("select 1;");
        var rendered = GeneratedFileHeader.Render("database/queries/pgsql/a.sql", sourceHash, "SELECT 1;");

        var parsed = GeneratedFileHeader.TryParse(rendered);
        Assert.NotNull(parsed);
        Assert.Equal("database/queries/pgsql/a.sql", parsed.SourcePath);
        Assert.Equal(sourceHash, parsed.SourceHash);
        Assert.True(parsed.BodyIntact);

        var hex = new string('a', 64);
        var badHex = new string('z', 64);
        Assert.Null(GeneratedFileHeader.TryParse("select 1;"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Wrong: x\n-- Source-Hash: {hex}\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Wrong: {hex}\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Source-Hash: {hex}\n-- Wrong: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Source-Hash: {hex}\n-- Body-Hash: {hex}\nnot-blank\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source:  \n-- Source-Hash: {hex}\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Source-Hash: short\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Source-Hash: {badHex}\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"{GeneratedFileHeader.Banner}\n-- Source: a\n-- Source-Hash: {hex}\n-- Body-Hash: {badHex}\n\nSELECT 1;\n"));
        Assert.Null(GeneratedFileHeader.TryParse($"-- Other banner\n-- Source: a\n-- Source-Hash: {hex}\n-- Body-Hash: {hex}\n\nSELECT 1;\n"));
    }

    [Fact]
    public void ParameterRewriterIgnoresCommentsStringsAndDollarQuotedLiterals()
    {
        var sql = """
            -- comment with @ignored_line
            /* block with @ignored_block */
            select
                '@in_string' as s1,
                'it''s @still_string' as s2,
                $$dollar @ignored_dollar$$ as s3,
                $tag$tagged @ignored_tag$tag$ as s4,
                "col@ident" as s5,
                @first_param as p1,
                @first_param as p2,
                @second_param as p3;
            """;

        var (rewritten, map) = ParameterRewriter.Rewrite(sql);
        Assert.Contains("$1 as p1", rewritten, StringComparison.Ordinal);
        Assert.Contains("$1 as p2", rewritten, StringComparison.Ordinal);
        Assert.Contains("$2 as p3", rewritten, StringComparison.Ordinal);
        Assert.Contains("@ignored_line", rewritten, StringComparison.Ordinal);
        Assert.Contains("@ignored_block", rewritten, StringComparison.Ordinal);
        Assert.Contains("@in_string", rewritten, StringComparison.Ordinal);
        Assert.Contains("@ignored_dollar", rewritten, StringComparison.Ordinal);
        Assert.Contains("@ignored_tag", rewritten, StringComparison.Ordinal);
        Assert.Equal("@first_param", map[1]);
        Assert.Equal("@second_param", map[2]);

        var (opSql, opMap) = ParameterRewriter.Rewrite("select a@b, 1@b, 1.5@b, 's'@b, (1)@b, arr[1]@b, @p@b;");
        Assert.Contains("a@b", opSql, StringComparison.Ordinal);
        Assert.Contains("1@b", opSql, StringComparison.Ordinal);
        Assert.Contains("1.5@b", opSql, StringComparison.Ordinal);
        Assert.Contains("'s'@b", opSql, StringComparison.Ordinal);
        Assert.Contains("(1)@b", opSql, StringComparison.Ordinal);
        Assert.Contains("arr[1]@b", opSql, StringComparison.Ordinal);
        Assert.Single(opMap);
    }

    [Fact]
    public void ParameterRewriterHandlesMultiByteUtf8CharactersBeforeParameters()
    {
        var sql = "select '€ café 🚀' as label, $1 as existing, @first_param as p1 where amount>=@second_param;";
        var (rewritten, map) = ParameterRewriter.Rewrite(sql);

        Assert.Equal("select '€ café 🚀' as label, $1 as existing, $2 as p1 where amount>= $3;", rewritten);
        Assert.Equal(2, map.Count);
        Assert.Equal("@first_param", map[2]);
        Assert.Equal("@second_param", map[3]);
    }

    [Fact]
    public void DirectiveParserReportsInvalidAndOrphanedSkipDirectives()
    {
        var (_, missingReason) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/1_a.sql", "1_a.sql", SqlFileKind.Migration, "pgsql",
            "-- +translate skip sqlite:\ncreate table a (id int primary key);");
        Assert.NotEmpty(missingReason);

        var (_, orphanSkip) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/1_b.sql", "1_b.sql", SqlFileKind.Migration, "pgsql",
            "create table a (id int primary key);\n-- +translate skip sqlite: trailing skip with no statement");
        Assert.NotEmpty(orphanSkip);

        var (withFk, noErrors) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/1_c.sql", "1_c.sql", SqlFileKind.Migration, "pgsql",
            "-- +migrate WithoutForeignKeys\n-- +migrate Up\ncreate table a (id int primary key);");
        Assert.Empty(noErrors);
        Assert.True(withFk!.WithoutForeignKeys);

        var (_, syntaxErr) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/1_d.sql", "1_d.sql", SqlFileKind.Migration, "pgsql",
            "select from where;");
        Assert.NotEmpty(syntaxErr);
    }

    [Fact]
    public void TranslatesValuesWithOrderingAndNonInPlaceAddColumns()
    {
        var m1 = SqliteTranslationTargetTests.Parse("20260101000001_init.sql", SqlFileKind.Migration, """
            -- +migrate Up
            create table events (
                id bigint generated by default as identity primary key,
                note text null,
                happened_at timestamptz not null default now(),
                local_at timestamp not null,
                at_time time not null,
                parent_id bigint references events (id) deferrable initially immediate
            );
            """);
        var m2 = SqliteTranslationTargetTests.Parse("20260101000002_add_unique_and_expr_default.sql", SqlFileKind.Migration, """
            -- +migrate Up
            alter table events add column token text unique;
            alter table events add column created_at timestamptz default now();
            """);
        var q1 = SqliteTranslationTargetTests.Parse("values_and_sets.sql", SqlFileKind.Query, """
            values (1, 'a'), (2, 'b');
            values (1), (2), (3) order by 1 desc limit 1 offset 1;
            (select 1 union all select 2) except select 1;
            select 1 union all (select 1 except select 1);
            """);

        var outputs = new SqliteTranslationTarget().TranslateAll([m1, m2, q1]);
        Assert.All(outputs, static o => Assert.True(o.Succeeded, string.Join('\n', o.Diagnostics.Select(static d => d.Format()))));
        var alterBody = outputs[1].RenderedBody!;
        var queryBody = outputs[2].RenderedBody!;
        Assert.Contains("-- +migrate WithoutForeignKeys", alterBody, StringComparison.Ordinal);
        Assert.Contains("SELECT * FROM (VALUES (1), (2), (3)) ORDER BY 1 DESC NULLS FIRST LIMIT 1 OFFSET 1;", queryBody, StringComparison.Ordinal);
        Assert.Contains("SELECT * FROM (SELECT 1 AS \"?column?\" UNION ALL SELECT 2 AS \"?column?\") EXCEPT SELECT 1 AS \"?column?\";", queryBody, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesRangeFunctionFromItemAndTranslatorArgumentErrors()
    {
        var q = SqliteTranslationTargetTests.Parse("rf.sql", SqlFileKind.Query, "select * from generate_series(1, 5);");
        Assert.False(new SqliteTranslationTarget().Translate(q).Succeeded);

        var badTable = SqliteTranslationTargetTests.Parse("like_tbl.sql", SqlFileKind.Migration, "create table t (like other);");
        Assert.False(new SqliteTranslationTarget().Translate(badTable).Succeeded);

        var badDrop = SqliteTranslationTargetTests.Parse("bad_drop.sql", SqlFileKind.Migration, "drop table a.b.c;");
        Assert.False(new SqliteTranslationTarget().Translate(badDrop).Succeeded);

        var badTypeSchema = SqliteTranslationTargetTests.Parse("bad_type.sql", SqlFileKind.Migration, "create table t (id int primary key, x custom_schema.my_type);");
        Assert.False(new SqliteTranslationTarget().Translate(badTypeSchema).Succeeded);

        var badDeferrable = SqliteTranslationTargetTests.Parse("bad_def.sql", SqlFileKind.Migration, "create table t (id int primary key, x int unique deferrable);");
        Assert.False(new SqliteTranslationTarget().Translate(badDeferrable).Succeeded);

        var translator = new SqlTranslator([new SqliteTranslationTarget()]);
        Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(Path.GetTempPath(), "mysql", ["sqlite"]));
        Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(Path.GetTempPath(), "pgsql", []));
        Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(Path.GetTempPath(), "pgsql", ["pgsql"]));
        Assert.Throws<ArgumentException>(() => translator.TranslateDirectory(Path.GetTempPath(), "pgsql", ["unknown"]));
    }
}
