using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

public sealed class IndexTests
{
    /// <summary>PostgreSQL builds many of these indexes, and then fails for a row of the old version.</summary>
    public static TheoryData<string> UnsureColumns =>
    [
        "(missing)",
        "(id) include (missing)",
        "((users.risky))",
        "((public.users.risky))",
        "((people.name))",
        "(id) where users.risky is null",
        "(doc)",
        "(docs)",
        "(spots)",
        "(pair)",
        "(spot)",
        "((coalesce(docs, '{}')))",
        "((docs collate \"C\"))",
        "(name collate loose)",
        "using hash (prices)",
        "using hash ((nullif(prices, '{}')))",
        "using hash ((nullif(coalesce(prices, '{}'), '{}')))",
        "using spgist (lower(loose))",
        "((coalesce('a', 'b')))",
        "using gin (docs)",
        "using gin (loose)",
        "using hnsw (name)",
        "using bloom (id)",
        "(place)",
    ];

    [Theory]
    [InlineData("on users (name)")]
    [InlineData("on app.users (queue, id desc) include (name) where reserved_at is null")]
    [InlineData("on users using gin (data jsonb_path_ops) with (fastupdate = off)")]
    [InlineData("on users using hnsw (place vector_cosine_ops)")]
    [InlineData("on users (pg_catalog.lower(name), coalesce(nick, ''), (data ->> 'age')) where state in ('a', 'b') and kind <> 'x'::text")]
    [InlineData("on users (lower(name), trim(nick), length(btrim(name, 'x')), pg_catalog.upper(coalesce(nick, 'a')) collate \"C\")")]
    [InlineData("on users (name collate \"C\") where (active is true or rank between 1 and 2) and name like 'a%'")]
    [InlineData("on users (name) where 5 < rank and not state = any (array['a']) and name like 'a\\\\'")]
    [InlineData("on users (loose, tags, moods, mood, mail) include (doc) where doc is null and users.mood = 'a'")]
    [InlineData("on users using gin (tags array_ops, name extensions.gin_trgm_ops, state pg_catalog.text_ops)")]
    [InlineData("on app.users using gist (spot) where app.users.id > 1")]
    [InlineData("on users (nullif(name, ''), (rank > 1), (active is true), (data -> 'a')) where nullif(name, '') like 'a%'")]
    [InlineData("on users (coalesce(day, '2026-01-01'), coalesce(at, '2026-01-01'::timestamptz)) where day < '2026-01-01'::timestamp")]
    [InlineData("on users (id) where name like '%a'::text or nick like any (array['a%', '%b'::text]::text[]) or mail like 'a%'")]
    [InlineData("on users (id) where mood = 'a'::mood or mood in ('a'::public.mood, 'b')")]
    [InlineData("on users (((data -> 'a') ->> 'b')) where data @> '{\"a\": 1}'::jsonb and at < '2026-01-01'::timestamptz")]
    public void AConcurrentIndexOnAnExistingTableIsAccepted(string index) => Assert.Empty(Checked.Sql($"create index concurrently i {index}"));

    [Theory]
    [InlineData("(((data ->> 'age')::int))")]
    [InlineData("(app.lower(name))")]
    [InlineData("(upper(name))")]
    [InlineData("(lower(id))")]
    [InlineData("(md5(name))")]
    [InlineData("(ltrim(name, nick))")]
    [InlineData("((total / parts))")]
    [InlineData("((case when active then name end))")]
    [InlineData("((array[num, flt]))")]
    [InlineData("(coalesce(num, flt))")]
    [InlineData("(name app.my_ops)")]
    [InlineData("(name app.text_ops)")]
    [InlineData("(name gin_trgm_ops)")]
    [InlineData("(id) where loose like 'a%'")]
    [InlineData("(id) where docs = '{}'")]
    [InlineData("(id) where name collate missing = 'a'")]
    [InlineData("(name) where to_number(name, '9') > 1")]
    [InlineData("(name) where name like pattern")]
    [InlineData("(name) where name like 'a\\'")]
    [InlineData("(name) where name like 'a\\\\\\'")]
    [InlineData("(name) where name not like 'a\\'")]
    [InlineData("(name) where 'a' like name")]
    [InlineData("(name) where name like '%\\a'::varchar(2)")]
    [InlineData("(name) where name like '%\\a'::char(2)::text")]
    [InlineData("(name) where name like any (array['%\\a']::varchar(2)[])")]
    [InlineData("(name) where name like any ('{\"%\\\\\"}')")]
    [InlineData("(name) where name like any (array['{\"%\\\\\"}'::text[]])")]
    [InlineData("(name) where name not like all (array['a', 'b\\'])")]
    [InlineData("(name) where raw like 'a%'")]
    [InlineData("(name) where lower(loose) like 'a%'")]
    [InlineData("(coalesce(day, '2026-01-01'::timestamp))")]
    [InlineData("(id) where pair = 'a'::pair")]
    [InlineData("(name) where name like 'a#%' escape '#'")]
    [InlineData("(name) where num < flt")]
    [InlineData("(name) where num between 1 and flt")]
    [InlineData("(name) where num in (1, flt)")]
    [InlineData("(name) where num < '1'::float8")]
    [InlineData("(name) where num < '1'::app.rate")]
    [InlineData("(name) where num is distinct from flt")]
    [InlineData("(name) where (num, 1) = (1, 1)")]
    public void AnExpressionThatCanFailIsRefused(string index) =>
        Checked.AssertOne("can fail for a row", $"create index concurrently i on users {index}");

    /// <summary>Text with <c>\u0000</c> is valid in <c>json</c>, but every operator that looks into it fails.</summary>
    [Theory]
    [InlineData("((doc ->> 'a'))")]
    [InlineData("((doc #>> '{a}'))")]
    [InlineData("(id) where (users.doc -> 'a') is null")]
    [InlineData("(id) where (doc #> '{a}') is null")]
    [InlineData("((missing ->> 'a'))")]
    [InlineData("((name ->> 'a'))")]
    [InlineData("((coalesce(data, '{}') ->> 'a'))")]
    [InlineData("(((data ->> 'a') ->> 'b'))")]
    public void AnIndexThatLooksIntoAnotherTypeThanJsonbIsRefused(string index) =>
        Checked.AssertOne("not surely of the type 'jsonb'", $"create index concurrently i on users {index}");

    [Theory]
    [InlineData("alter table users add column extra {0}", "users")]
    [InlineData("alter table public.users add column extra {0}", "users")]
    [InlineData("create table items (id int, extra {0})", "items")]
    [InlineData("create table items (id int); alter table items add column extra {0}", "items")]
    public void AnIndexMayLookIntoAPendingColumnOfTheTypeJsonb(string before, string table)
    {
        ArgumentNullException.ThrowIfNull(before);
        var index = $"create index concurrently i on {table} ((extra ->> 'a'), lower(extra ->> 'b'))";
        Assert.Empty(Checked.FilesAfter(["1.sql"], before.Replace("{0}", "jsonb", StringComparison.Ordinal), index));
        Assert.Contains(
            "'jsonb'",
            Assert.Single(Checked.FilesAfter(["1.sql"], before.Replace("{0}", "json", StringComparison.Ordinal), index)).Reason,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create table items (like users)", "create index concurrently i on items ((data ->> 'a'))", "'jsonb'")]
    [InlineData("create table app.people (id int)", "create index concurrently i on people (id)", "not sure which table")]
    [InlineData("create schema b", "create index concurrently i on b.people (id)", "not sure which table")]
    public void AnUnknownColumnOrTableIsRefused(string first, string second, string reason) =>
        Assert.Contains(reason, Assert.Single(Checked.FilesAfter(["1.sql"], first, second)).Reason, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(UnsureColumns))]
    public void AColumnThatIsUnknownOrCannotBeComparedIsRefused(string index) =>
        Checked.AssertOne("not known, or whose type", $"create index concurrently i on users {index}");

    [Fact]
    public void FullTextSearchHasItsOwnWayOut() => Assert.Contains(
        "nullable column of the type 'tsvector'",
        Assert.Single(Checked.Sql("create index concurrently i on users using gin (to_tsvector('english', name))")).WayOut,
        StringComparison.Ordinal);

    [Theory]
    [InlineData("create index on users (name)", "blocks its writes")]
    [InlineData("create unique index concurrently i on users (name)", "adds a unique index")]
    [InlineData("create index concurrently on users (name)", "without a name")]
    [InlineData("create index concurrently if not exists i on users (name)", "'if not exists'")]
    [InlineData("create table items (id int); create index if not exists i on items (id)", "'if not exists'")]
    [InlineData("create table items (id int); create index concurrently i on items (id)", "next to other statements")]
    public void AnIndexThatBlocksOrHidesAFailureIsRefused(string sql, string reason) => Checked.AssertOne(reason, sql);

    [Fact]
    public void AReleasedFileHasAWayOut() => Assert.Contains(
        "If the file is already released, do not change it.",
        Assert.Single(Checked.Sql("create index concurrently if not exists i on users (name)")).WayOut,
        StringComparison.Ordinal);

    [Fact]
    public void TheWayOutSaysHowToRecover()
    {
        foreach (var sql in (string[])["create index concurrently if not exists i on users (name)", "create index concurrently on users (name)"])
            Assert.Contains("drop the invalid index", Assert.Single(Checked.Sql(sql)).WayOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AConcurrentIndexNeedsAMigrationWithoutATransaction()
    {
        var migration = new DescribedMigration("1.sql", "a", "create index concurrently i on users (name)");
        var problem = Assert.Single(Checked.Find([migration], RunningVersion.None, []));
        Assert.Contains("in a migration that uses a transaction", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("-- +migrate NoTransaction", problem.WayOut, StringComparison.Ordinal);
    }
}
