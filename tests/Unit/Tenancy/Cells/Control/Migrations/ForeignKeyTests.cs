using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>Foreign keys of new tables, which act when the old version deletes or changes a row.</summary>
public sealed class ForeignKeyTests
{
    private const string Orders = "create table orders (id int primary key, user_id int unique references users (id) on delete cascade)";
    private const string Trigger = "create trigger t after insert or update or delete on {0} for each row execute function history.capture()";

    public static TheoryData<string> OtherKeys =>
    [
        "country text references countries on delete cascade",
        "user_id int references users (id)",
        "user_id int references app.users (id) on delete restrict",
        "user_id int references users (id) on delete set null",
        "user_id int references users (id) on delete set null, until timestamptz check (until > now())",
        "user_id int references users (id) on delete set default",
        "user_id int references users (id) on delete cascade on update cascade",
        "user_id int references users (id) on delete cascade on update restrict",
        "user_id int references users (id) match full on delete cascade",
        "email text references users (email) on delete cascade",
        "email varchar(5) references users (email) on update cascade on delete cascade",
        "a int, b int, foreign key (a, b) references users (id, team_id) on delete cascade",
        "id int, foreign key (id) references users on delete cascade",
    ];

    public static TheoryData<string> OtherIndexes =>
    [
        "",
        "create index on items (kind, user_id)",
        "create index on items ((user_id + 0))",
        "create index on items (user_id) where kind > 1",
        "create index on items using brin (user_id)",
        "create index on only items (user_id)",
        "alter table items add primary key (kind, user_id)",
        "create table parts () inherits (items); create index on parts (user_id)",
    ];

    [Theory]
    [MemberData(nameof(OtherKeys))]
    public void AnyOtherKeyToAnOldTableIsRefused(string columns) => Checked.AssertOne("foreign key to", $"create table items ({columns})");

    [Theory]
    [InlineData("references users on delete cascade")]
    [InlineData("references users (id) on delete set null")]
    [InlineData("references users (id) match full on delete cascade")]
    public void ALaterKeyFollowsTheSameRule(string key) =>
        Checked.AssertOne("foreign key to", "create table items (user_id int unique)", $"alter table items add foreign key (user_id) {key}");

    [Theory]
    [InlineData("create table lines (order_id int primary key references orders (id))")]
    [InlineData("create table lines (order_id int unique references orders on delete restrict)")]
    [InlineData("create table lines (order_id int unique references orders on delete set null)")]
    [InlineData("alter table orders add column parent_id int unique references orders (id)")]
    [InlineData("create table lines (id int primary key, order_id int unique references orders on delete cascade); create table parts (line_id int references lines)")]
    [InlineData("create table parts partition of orders default; create table lines (order_id int references parts)")]
    public void AKeyToATableThatADeleteReachesNeedsTheCascade(string sql)
    {
        Checked.AssertOne("can reach", $"{Orders}; {sql}");
        Checked.AssertOne("can reach", Orders, sql);
    }

    [Fact]
    public void ACascadeThatALaterMigrationAddsIsSeen()
    {
        var problem = Assert.Single(Checked.Files(
            "create table orders (id int primary key, user_id int unique); create table lines (order_id int references orders)",
            "alter table orders add foreign key (user_id) references users (id) on delete cascade"));
        Assert.Equal("1.sql", problem.Migration);
        Assert.StartsWith("Statement 2 ", problem.Reason, StringComparison.Ordinal);
    }

    /// <summary>PostgreSQL runs the delete with the rights of the owner, who may have no right to use the schema.</summary>
    [Theory]
    [InlineData("alter table orders owner to other")]
    [InlineData("create table lines (order_id int unique references orders on delete cascade); alter table lines owner to other")]
    public void AReachedTableKeepsItsOwner(string sql) => Checked.AssertOne("another owner", $"{Orders}; {sql}");

    /// <summary>Without an index, each delete of the old version reads the whole new table.</summary>
    [Theory]
    [MemberData(nameof(OtherIndexes))]
    public void AReachedKeyNeedsAnIndex(string sql) =>
        Checked.AssertOne("without an index", $"create table items (kind int, user_id int references users (id) on delete cascade); {sql}");

    [Theory]
    [InlineData("create index on items (user_id, kind)")]
    [InlineData("create index on items using hash (user_id)")]
    [InlineData("create unique index on items (user_id desc)")]
    [InlineData("alter table items add unique (user_id, kind)")]
    public void AnIndexThatStartsWithTheColumnIsEnough(string sql)
    {
        const string Items = "create table items (id int primary key, kind int, user_id int not null references users (id) on delete cascade)";
        Assert.Empty(Checked.Sql($"{Items}; {sql}"));
        Assert.Empty(Checked.Files(Items, sql));
    }

    /// <summary>The history needs an actor, and an old version that deletes from a table without a history may have none.</summary>
    [Fact]
    public void AnAuditedTableIsReachedOnlyFromAnAuditedOne()
    {
        var audited = $"{Orders}; {Trigger.Replace("{0}", "orders", StringComparison.Ordinal)}";
        const string Lines = "create table lines (order_id int primary key references orders on delete cascade)";
        var line = Trigger.Replace("{0}", "lines", StringComparison.Ordinal);

        Checked.AssertOne("history trigger", audited);
        Assert.Contains("Statement 2 ", Assert.Single(Checked.Sql($"{Orders}; {Lines}; {line}")).Reason, StringComparison.Ordinal);
        Assert.Empty(Checked.WithHistory(audited, $"{Lines}; {line}"));
    }

    /// <summary>A pending statement that changes a fact is refused itself, so no later statement can rely on an old fact.</summary>
    [Theory]
    [InlineData("drop trigger capture on users")]
    [InlineData("alter table users disable trigger capture")]
    [InlineData("alter table users enable replica trigger capture")]
    [InlineData("create or replace trigger capture after delete on users for each row execute function f()")]
    [InlineData("alter trigger capture on users rename to other")]
    [InlineData("drop table users")]
    [InlineData("alter table users rename to people")]
    [InlineData("alter table users alter column data type json")]
    [InlineData("alter schema public rename to app")]
    [InlineData("alter extension citext set schema app")]
    [InlineData("create or replace function history.capture() returns trigger language plpgsql as 'begin end'")]
    [InlineData("do $$ begin drop trigger capture on users; end $$")]
    [InlineData("set search_path to app")]
    [InlineData("this is not sql")]
    [InlineData(null)]
    public void AChangeOfAFactIsRefused(string? change)
    {
        Assert.NotEmpty(Checked.WithHistory(change));
        Assert.NotEmpty(Checked.WithHistory(change, $"{Orders}; {Trigger.Replace("{0}", "orders", StringComparison.Ordinal)}"));
    }

    /// <summary>The running version already uses the first file, so its table is not new, and the catalog of this database does not have it.</summary>
    [Fact]
    public void ATableOfAPendingFileThatTheRunningVersionKnowsNeedsItsOwnTrigger()
    {
        const string Kinds = "create table kinds (id int primary key)";
        const string Items = "create table items (kind_id int primary key references kinds (id) on delete cascade)";
        var kind = Trigger.Replace("{0}", "kinds", StringComparison.Ordinal);
        var item = Trigger.Replace("{0}", "items", StringComparison.Ordinal);
        Assert.Empty(Checked.FilesAfter(["1.sql"], $"{Kinds}; {kind}", $"{Items}; {item}"));
        Assert.Contains("history trigger", Assert.Single(Checked.FilesAfter(["1.sql"], Kinds, $"{Items}; {item}")).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create table items (user_id int primary key references orders (id) on delete cascade)")]
    [InlineData("create table app.people (id int primary key); create table items (user_id int primary key references people (id) on delete cascade)")]
    public void AKeyToAnUnknownTableIsRefused(string sql) => Checked.AssertOne("not sure which table", sql);

    /// <summary>With another type, PostgreSQL may read the whole table although it has an index.</summary>
    [Theory]
    [InlineData("create table items (user_id bigint primary key references users (id) on delete cascade)")]
    [InlineData("create table items (user_id numeric unique references users (id) on delete cascade)")]
    [InlineData("create table items (user_id app.number unique references users (id) on delete cascade)")]
    [InlineData("create table items (like people); alter table items add unique (id), add foreign key (id) references users (id) on delete cascade")]
    [InlineData("create table orders (id bigserial primary key, user_id int unique references users (id) on delete cascade); create table lines (order_id int unique references orders on delete cascade)")]
    [InlineData("create table orders (code text primary key, user_id int unique references users (id) on delete cascade); create table lines (code text collate \"C\" unique references orders on delete cascade)")]
    [InlineData("create table orders (pair pair primary key, user_id int unique references users (id) on delete cascade); create table lines (pair pair unique references orders on delete cascade)")]
    public void AReachedKeyNeedsTheTypeOfTheOtherColumn(string sql) => Checked.AssertOne("same type", sql);

    /// <summary>Only the index has the columns of the primary key, so the key must name its column.</summary>
    [Theory]
    [InlineData("create table notes (id int not null, user_id int unique references users (id) on delete cascade); create unique index notes_id on notes (id); alter table notes add primary key using index notes_id")]
    [InlineData("create table bases (id int primary key); create table notes (like bases including all); alter table notes add column user_id int unique references users (id) on delete cascade, add column id int")]
    public void AKeyWithoutItsColumnSaysThatThePrimaryKeyIsUnknown(string notes)
    {
        const string Lines = "create table lines (note_id int primary key references notes on delete cascade)";
        var problem = Checked.Sql($"{notes}; {Lines}")[^1];
        Assert.Contains("without naming its column. The check does not know the primary key of notes", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("'references notes (id) on delete cascade'", problem.WayOut, StringComparison.Ordinal);
        Assert.DoesNotContain(Checked.Sql($"{notes}; {Lines.Replace("notes", "notes (id)", StringComparison.Ordinal)}"), static found => found.Reason.Contains("to notes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("create table items (user_id int primary key references users (id) on delete cascade)")]
    [InlineData("create table kinds (id int primary key, code text unique, parent_id int references kinds); create table items (kind_id int not null references kinds, code text references kinds (code) on update cascade on delete set null)")]
    [InlineData("create table orders (id int primary key, user_id int unique references users (id) on delete cascade); create table lines (order_id int not null primary key references orders on delete cascade)")]
    [InlineData("create table orders (id bigserial, code text, user_id int unique references users (id) on delete cascade, primary key (code, id)); create table lines (code text, order_id bigint, primary key (order_id), foreign key (code, order_id) references orders on delete cascade)")]
    [InlineData("create table orders (code text collate \"C\" primary key, user_id int unique references users (id) on delete cascade); create table lines (code text collate pg_catalog.\"C\" primary key references orders on delete cascade)")]
    [InlineData("create table orders (code text collate \"default\" primary key, user_id int unique references users (id) on delete cascade); create table lines (code text primary key references orders on delete cascade)")]
    [InlineData("create table orders (state mood primary key, user_id int unique references users (id) on delete cascade); create table lines (state public.mood primary key references orders on delete cascade)")]
    [InlineData("create type level as enum ('a'); create table orders (state level primary key, user_id int unique references users (id) on delete cascade); create table lines (state level primary key references orders on delete cascade)")]
    [InlineData("create table orders (id int primary key, user_id int not null unique check (user_id > 0) references users (id) on delete cascade)")]
    public void AKeyThatNeverStopsTheOldVersionIsAccepted(string sql) => Assert.Empty(Checked.Sql(sql));

    /// <summary>PostgreSQL refuses to delete a published row that no primary key names, and a deferrable key does not count.</summary>
    [Theory]
    [InlineData("create table notes (note_id int, user_id int references users (id) on delete cascade); create index on notes (user_id)")]
    [InlineData("create table notes (tag_id int, user_id int references users (id) on delete cascade, unique (user_id, tag_id))")]
    [InlineData("create table notes (user_id int primary key deferrable references users (id) on delete cascade)")]
    [InlineData("create table notes (user_id int references users (id) on delete cascade, primary key (user_id) deferrable initially deferred)")]
    [InlineData("create table notes (user_id int unique references users (id) on delete cascade); alter table notes add primary key (user_id) deferrable")]
    [InlineData("create table orders (user_id int primary key references users (id) on delete cascade); create table notes (order_id int unique references orders on delete cascade)")]
    public void AReachedTableNeedsAPrimaryKey(string sql)
    {
        Checked.AssertOne("on the table notes, which has no primary key", sql);
        Assert.Contains("primary key (first_id, second_id)", Assert.Single(Checked.Sql(sql)).WayOut, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create table notes (tag_id int, user_id int references users (id) on delete cascade, primary key (user_id, tag_id))")]
    [InlineData("create table notes (user_id int primary key not deferrable references users (id) on delete cascade)")]
    [InlineData("create table notes (user_id int not null references users (id) on delete cascade); alter table notes add primary key (user_id)")]
    [InlineData("create table notes (user_id int unique references users (id) on delete cascade); alter table notes add column id bigserial primary key")]
    [InlineData("create table notes (note_id int, user_id int)")]
    public void APrimaryKeyInAnyFormIsEnough(string sql) => Assert.Empty(Checked.Sql(sql));

    /// <summary>PostgreSQL refuses to move a row out of a partition to which a key refers.</summary>
    [Fact]
    public void AKeyToAPartitionIsRefused()
    {
        const string Items = "create table items (user_id int primary key references users (id) on delete cascade)";
        var facts = Checked.Facts with { Tables = [Checked.Table("public", "users", isPartition: true)] };
        Assert.Contains("a partition of another table", Assert.Single(Checked.With(facts, Items)).Reason, StringComparison.Ordinal);
        Assert.Contains("a partition of another table", Assert.Single(Checked.FilesAfter(
            ["1.sql"],
            "create table logs (id int primary key) partition by range (id); create table parts partition of logs (id) default",
            "create table lines (log_id int unique references parts (id) on delete cascade)")).Reason, StringComparison.Ordinal);
    }

    /// <summary>The search path decides which of the two tables a name without a schema means.</summary>
    [Theory]
    [InlineData("create table lines (order_id int references orders (id))", "adds a foreign key to orders")]
    [InlineData("create index on orders (id)", "creates an index on orders")]
    [InlineData("alter table orders add column a int", "changes the table orders")]
    [InlineData("insert into orders values (1)", "inserts rows into orders")]
    [InlineData("alter table users add column a orders", "not built in")]
    public void ANameThatTwoNewTablesHaveIsUnknown(string use, string reason)
    {
        const string First = "create table orders (id int primary key, user_id int unique references users (id) on delete cascade)";
        const string Second = "create table app.orders (id int primary key)";
        Checked.AssertOne(reason, First, "create schema app", Second, use);
        Checked.AssertOne(reason, $"{Second}; {First}; {use}");
        Checked.AssertOne(reason, First, "create view app.orders as select 1", use);
    }

    [Fact]
    public void TheMessageNamesTheCostAndTheAlternatives()
    {
        var wayOut = Assert.Single(Checked.Sql("create table items (user_id int references users)")).WayOut;
        Assert.Contains("references users (id) on delete cascade", wayOut, StringComparison.Ordinal);
        Assert.Contains("deletes the rows of the new table too", wayOut, StringComparison.Ordinal);
        Assert.Contains("a plain column without a foreign key", wayOut, StringComparison.Ordinal);
        Assert.Contains("when no old version runs", wayOut, StringComparison.Ordinal);
    }
}
