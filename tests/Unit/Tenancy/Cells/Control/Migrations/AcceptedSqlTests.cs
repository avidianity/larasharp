using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

public sealed class AcceptedSqlTests
{
    [Theory]
    [InlineData("create schema app")]
    [InlineData("create schema if not exists app")]
    [InlineData("create table app.items (id bigserial primary key, code text not null unique check (code <> ''), at timestamptz default now())")]
    [InlineData("create unlogged table items (id bigint generated always as identity, twice bigint generated always as (id * 2) stored)")]
    [InlineData("create table items (price app.positive)")]
    [InlineData("create table items (like users including all)")]
    [InlineData("create sequence numbers as int")]
    [InlineData("create type mood as enum ('a', 'b')")]
    [InlineData("create type pair as (a int, b text)")]
    [InlineData("create type span as range (subtype = int4)")]
    [InlineData("create view names as select lower(name) from users")]
    [InlineData("comment on table users is 'people'")]
    [InlineData("comment on column users.name is null")]
    [InlineData("-- only a comment")]
    public void ANewObjectAndACommentAreAccepted(string sql) => Assert.Empty(Checked.Sql(sql));

    [Theory]
    [InlineData("alter table users add column note text")]
    [InlineData("alter table users add note text null")]
    [InlineData("alter table only app.\"Users\" add column \"Note\" varchar(20) collate \"C\"")]
    [InlineData("alter table users add column a int not null default -1, add column b boolean default false")]
    [InlineData("alter table users add column rate numeric(4, 2) not null default 1.5")]
    [InlineData("alter table users add column data jsonb not null default '{}'::jsonb")]
    [InlineData("alter table users add column tags text[] not null default array['a', 'b']::text[]")]
    [InlineData("alter table users add column wait pg_catalog.interval default interval '1 day'")]
    [InlineData("alter table users add column amount int default ('5'::text)::int")]
    [InlineData("alter table users add column note text default null")]
    [InlineData("alter table users add column at timestamptz not null default now(), add column day date default current_date")]
    [InlineData("alter table users add column at timestamp default transaction_timestamp(), add column hour time default localtime(0)")]
    [InlineData("alter table users add column day date not null default (now())::date")]
    [InlineData("alter table users add column nick citext, add column place vector(3) null, add column spot extensions.geometry(point, 4326)")]
    [InlineData("create type app.mood as enum ('a'); alter table users add column mood app.mood not null default 'a'::app.mood")]
    [InlineData("alter table users add column m mood, add column n public.mood, add column o mood[], add column p mood not null default 'a'")]
    public void AColumnThatIsNullableOrHasAConstantDefaultIsAccepted(string sql) => Assert.Empty(Checked.Sql(sql));

    [Fact]
    public void APartitionOfATableOfTheSameMigrationIsAccepted() =>
        Assert.Empty(Checked.Sql("create table events (at date) partition by range (at); create table events_all partition of events default"));
}
