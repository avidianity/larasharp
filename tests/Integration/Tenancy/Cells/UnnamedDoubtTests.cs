using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>An installation without a name that cannot tell whether there are cells must not work as if there were none.</summary>
[Trait("Category", "Integration")]
public sealed class UnnamedDoubtTests
{
    private const string NoTableRight = "permission denied for table cells";

    private const string Lost = "Warning The application cannot look for cells in the central database. It continues, and tries again every 5 seconds.";
    private const string Back = "Information The application can look for cells again.";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>The login had all rights that it needed before the owner created the tables of the cells.</summary>
    [DatabaseFact]
    public async Task RunningProcessWithoutRightsStopsWhenTheTablesAppear()
    {
        using var log = new CellLog();
        await TenancyDrivers.RunAsync("pgsql", async workspace =>
        {
            var app = new CellApp(workspace);
            await workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
            var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
            await using var loginLifetime = login.ConfigureAwait(false);
            await app.ExecuteAsync($"grant usage on schema framework to {login.Name}; grant select on all tables in schema framework to {login.Name}").ConfigureAwait(false);
            var owner = UseLogin(app, login);
            var time = new ManualTimeModule();
            var web = await TenancyWebApp.StartAsync(workspace, modules: [time, log]).ConfigureAwait(false);
            await using var lifetime = web.ConfigureAwait(false);
            Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));

            app.Set("DB_USERNAME", owner.Username!);
            app.Set("DB_PASSWORD", owner.Password!);
            await workspace.RunAsync("cell:install").ConfigureAwait(false);
            await workspace.RunAsync("migrate").ConfigureAwait(false);

            await AdvanceUntilStoppedAsync(web, time).ConfigureAwait(false);
        }, modules: new CellsTenancyServiceProvider()).ConfigureAwait(false);

        Assert.Equal(["Critical This process stops. " + MissingRight(NoTableRight)], log.Entries);
    }

    /// <summary>A process of the old installation has the login that worked before the cells.</summary>
    [DatabaseTheory]
    [InlineData("revoke select on framework.cells from {0}", NoTableRight)]
    [InlineData("revoke usage on schema framework from {0}", "permission denied for schema framework")]
    [InlineData(
        "alter table framework.cells rename column status to hidden",
        "The application could not read table 'framework.cells', so there may be cells. "
        + "If this installation belongs to a cell, set APP_INSTANCE to the name of the cell. If there are no cells, run 'cell:migrate'.")]
    public Task NewProcessInDoubtIsRefused(string sql, string reason) => CellApp.RunInCellAsync(async app =>
    {
        var message = reason.StartsWith("permission", StringComparison.Ordinal) ? MissingRight(reason) : reason;
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        await app.ExecuteAsync(
            $"grant usage on schema framework to {login.Name}; grant select, insert, update, delete on all tables in schema framework to {login.Name};"
            + sql.Replace("{0}", login.Name, StringComparison.Ordinal)).ConfigureAwait(false);
        UseLogin(app, login);
        app.Set("APP_INSTANCE", "");
        app.UseRedisCache();

        foreach (var command in (string[][])[["tenant:migrate"], ["schedule:run"], ["queue:work", "--stop-when-empty"], ["schedule:work"], ["tenant:list"]])
        {
            var (exitCode, output) = await app.Workspace.TryRunAsync(command).WaitAsync(TimeSpan.FromMinutes(1), CellApp.Token).ConfigureAwait(false);
            Assert.True(exitCode != 0, $"{command[0]}: {output}");
            Assert.Contains(message, output, StringComparison.Ordinal);
        }

        Assert.Equal(message, (await Assert.ThrowsAsync<InvalidDataException>(() => TenancyWebApp.StartAsync(app.Workspace)).ConfigureAwait(false)).Message);
    });

    /// <summary>This database has no tables of the cells, so the message must not say that it has.</summary>
    [DatabaseFact]
    public Task LoginThatCannotConnectLearnsWhichRightIsMissing() => TenancyDrivers.RunAsync("pgsql", async workspace =>
    {
        var app = new CellApp(workspace);
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        var database = UseLogin(app, login).Database;
        app.UseRedisCache();
        await app.ExecuteAsync($"revoke connect on database \"{database}\" from public").ConfigureAwait(false);

        var (exitCode, output) = await workspace.TryRunAsync("tenant:migrate").ConfigureAwait(false);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(MissingRight($"permission denied for database \"{database}\""), output, StringComparison.Ordinal);
    }, modules: new CellsTenancyServiceProvider());

    /// <summary>The lookup of a tenant does not read this table, so it works while the check waits. Another cell may then serve the same tenant.</summary>
    [DatabaseFact]
    public async Task ProcessThatCannotReadTheCellsForAMinuteStops()
    {
        using var log = new CellLog();
        await ServeAsync(log, async (app, web, time) =>
        {
            var blocker = await app.LockAsync("framework.cells").ConfigureAwait(false);
            await using var blockerLifetime = blocker.ConfigureAwait(false);

            await AdvanceUntilLoggedAsync(time, log, 1).ConfigureAwait(false);
            Assert.False(StoppingOf(web).IsCancellationRequested);
            Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));
            await AdvanceUntilStoppedAsync(web, time).ConfigureAwait(false);
        }).ConfigureAwait(false);

        Assert.Equal(
            [
                Lost,
                "Critical This process stops. The application could not read table 'framework.cells' for one minute, so there may be cells. "
                    + "If this installation belongs to a cell, set APP_INSTANCE to the name of the cell. "
                    + "If there are no cells, look for a transaction that locks this table, and start again.",
            ],
            log.Entries);
    }

    /// <summary>A migration can lock the table for some seconds.</summary>
    [DatabaseFact]
    public async Task ShortLockStopsNothing()
    {
        using var log = new CellLog();
        await ServeAsync(log, async (app, web, time) =>
        {
            for (var round = 1; round <= 3; round += 2)
            {
                var blocker = await app.LockAsync("framework.cells").ConfigureAwait(false);
                await using (blocker.ConfigureAwait(false))
                    await AdvanceUntilLoggedAsync(time, log, round).ConfigureAwait(false);
                await AdvanceUntilLoggedAsync(time, log, round + 1).ConfigureAwait(false);
                time.Clock.Advance(TimeSpan.FromMinutes(2));
            }

            Assert.False(StoppingOf(web).IsCancellationRequested);
        }).ConfigureAwait(false);

        Assert.Equal([Lost, Back, Lost, Back], log.Entries);
    }

    /// <summary>The database can answer again after the check, and the command must not take that for an installation without cells.</summary>
    [DatabaseFact]
    public Task CommandWithoutAnAnswerDoesNoWorkForATenant() => CellApp.RunInCellAsync(async app =>
    {
        app.Set("APP_INSTANCE", "");
        app.UseRedisCache();
        var proxy = StallingProxy.For(app);
        await using var lifetime = proxy.ConfigureAwait(false);
        proxy.Refuse(true);

        await app.Workspace.UseAsync(async services =>
        {
            proxy.Refuse(false);
            var error = await Assert.ThrowsAsync<TenancyException>(() =>
                TenancyWorkspace.InTenantAsync(services, "aa", static _ => Task.CompletedTask)).ConfigureAwait(false);
            Assert.Equal("The application could not look for cells. Check that the central database runs and that the DB settings are correct.", error.Message);
        }).ConfigureAwait(false);
    });

    /// <summary>An application that never used cells must survive a lost database, and its log must show that nobody looks for cells.</summary>
    [DatabaseFact]
    public async Task LostDatabaseIsReportedEachMinuteAndStopsNothing()
    {
        using var log = new CellLog();
        await ServeAsync(log, async (app, web, time) =>
        {
            var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres).Database!;
            var other = app.ServerOf("postgres");
            await CellApp.QueryAsync($"alter database \"{central}\" allow_connections false", other).ConfigureAwait(false);
            await CellApp.QueryAsync($"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{central}'", other).ConfigureAwait(false);

            await AdvanceUntilLoggedAsync(time, log, 2).ConfigureAwait(false);
            await CellApp.QueryAsync($"alter database \"{central}\" allow_connections true", other).ConfigureAwait(false);
            await AdvanceUntilLoggedAsync(time, log, 3).ConfigureAwait(false);

            Assert.False(StoppingOf(web).IsCancellationRequested);
            Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));
        }).ConfigureAwait(false);

        Assert.Equal([Lost, Lost], log.Entries.Take(2));
        Assert.Equal(Back, log.Entries.Last());
    }

    /// <summary>Runs a server without a name and with one tenant, whose clock the test moves.</summary>
    private static Task ServeAsync(CellLog log, Func<CellApp, TenancyWebApp, ManualTimeModule, Task> test) => CellApp.RunAsync(async app =>
    {
        await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        var time = new ManualTimeModule();
        var web = await TenancyWebApp.StartAsync(app.Workspace, modules: [time, log]).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);
        await test(app, web, time).ConfigureAwait(false);
    });

    private static string MissingRight(string reason) =>
        $"There may be cells, but the database login of this application has no right to look for them: {reason}. "
        + "If this installation belongs to a cell, set APP_INSTANCE to the name of the cell. "
        + "If there are no cells, grant the login the missing right. It needs connect on the central database, usage on schema 'framework' and select on table 'framework.cells'.";

    private static CancellationToken StoppingOf(TenancyWebApp web) => web.Web.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    private static Task AdvanceUntilStoppedAsync(TenancyWebApp web, ManualTimeModule time) => CellApp.WaitAsync(() =>
    {
        time.Clock.Advance(Interval);
        return Task.FromResult(StoppingOf(web).IsCancellationRequested);
    });

    private static Task AdvanceUntilLoggedAsync(ManualTimeModule time, CellLog log, int count) => CellApp.WaitAsync(() =>
    {
        time.Clock.Advance(Interval);
        return Task.FromResult(log.Entries.Count >= count);
    });

    /// <summary>Lets every later process use the login for the central database, and returns the settings of its owner.</summary>
    private static NpgsqlConnectionStringBuilder UseLogin(CellApp app, CellLogin login)
    {
        var owner = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        app.Set("TENANCY_DB_USERNAME", owner.Username!);
        app.Set("TENANCY_DB_PASSWORD", owner.Password!);
        app.Set("DB_USERNAME", login.Name);
        app.Set("DB_PASSWORD", login.Password);
        return owner;
    }
}
