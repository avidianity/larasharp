using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// PostgreSQL prints a list such as <c>status in ('a', 'b')</c> of a varchar in another way after a restore.
/// The check accepts only that, and still finds a change of the meaning in a definition with such a list.
/// </summary>
[Collection(CopyGroup.Name)]
public sealed class PrintTests(CopyServers servers)
{
    private const string Lists = "select pg_get_constraintdef(oid) from pg_constraint where conname = 'parcels_status_check'";

    [DatabaseFact]
    public async Task TheCheckFindsAChangedMeaning()
    {
        var move = await servers.CreateAsync(between: true).ConfigureAwait(false);
        var before = await move.AskSourceAsync(Lists).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        Assert.NotEqual(before, await move.To.RunAsync(move.Target, Lists, move.To.Control).ConfigureAwait(false));

        await StepTests.FindEachAsync(move, [
            ("drop index parcels_open; create index parcels_open on parcels (\"New code\") where status in ('open', 'sent') or (\"New code\" = 'q' and new_id > 0)", "condition of index public.parcels_open"),
            ("alter table parcels drop constraint parcels_status_check, add constraint parcels_status_check check (status in ('sent', 'open'))", "condition of constraint parcels_status_check on public.parcels"),
            ("alter domain grade drop constraint grade_check; alter domain grade add constraint grade_check check (value in ('a', 'b', 'c'))", "condition of constraint grade_check on public.grade"),
            ("alter policy parcels_open on parcels with check (status in ('open', 'y'))", "check of policy parcels_open on public.parcels"),
            ("create or replace trigger parcels_touch before update on parcels for each row when (new.status in ('open', 'sent') or old.status is distinct from new.status) execute function touch(' EXECUTE')", "condition of trigger parcels_touch on public.parcels"),
            ("alter table parcels alter column is_sent set expression as (status not in ('sent', 'lost'))", "default of column public.parcels.is_sent"),
            ("create or replace view open_parcels as select new_id, status in ('open', 'sent') as is_known from parcels where status in ('open', 'x')", "query of view public.open_parcels"),
            ("create or replace function is_known(code varchar default 'b') returns boolean language sql return code in ('a', 'b')", "definition of routine public.is_known"),
            ("drop table shares; create table shares (code varchar(9), id integer) partition by list ((code in ('a', 'c')))", "expressions of the partition key of public.shares"),
        ]).ConfigureAwait(false);
    }

    /// <summary>What stands around the expression counts letter by letter.</summary>
    [DatabaseFact]
    public async Task TheCheckFindsAChangeBesideTheExpression()
    {
        var move = await servers.CreateAsync(between: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);

        await StepTests.FindEachAsync(move, [
            ("alter table parcels drop constraint parcels_status_check, add constraint parcels_status_check check (status in ('open', 'sent')) not valid", "constraint parcels_status_check on public.parcels"),
            ("drop index parcels_mixed; create index parcels_mixed on parcels ((status in ('sent', 'open')), lower(\"New code\"), (\"New code\" || 'x') desc) include (level) where status in ('sent', 'x')", "column 3 of index public.parcels_mixed"),
            ("alter table parcels disable trigger parcels_touch", "trigger parcels_touch on public.parcels"),
            ("drop policy parcels_open on parcels; create policy parcels_open on parcels as restrictive using (status in ('open', 'sent') and exists (select from orders where orders.id = parcels.new_id and orders.note in ('a', 'b'))) with check (status in ('open', 'x'))", "policy parcels_open on public.parcels"),
            ("create or replace function is_known(code varchar default 'a') returns boolean language sql immutable return code in ('a', 'b')", "definition of routine public.is_known"),
        ]).ConfigureAwait(false);
    }

    /// <summary>
    /// The check drops the constraint of the domain before it prints the list again, and nothing else.
    /// PostgreSQL refuses a savepoint directly after that.
    /// </summary>
    [DatabaseFact]
    public async Task ADomainWithACheckIsNoDifference()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync("""
            create domain public.email as text check (value like '%@%');
            create table public.orders (id integer primary key, mail public.email, status varchar(9) check (status in ('open', 'paid')));
            """).ConfigureAwait(false);
        Assert.Equal(["0"], await move.AskSourceAsync(
            "select (select count(*) from pg_rewrite where oid >= 16384 and rulename <> '_RETURN') + (select count(*) from pg_statistic_ext)").ConfigureAwait(false));
        await move.FinishAsync().ConfigureAwait(false);
        await move.AskTargetAsync("insert into orders values (1, 'a@b', 'paid')").ConfigureAwait(false);
    }
}
