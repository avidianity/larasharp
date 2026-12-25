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
    private const string MissingRight =
        "The central database has the tables of the cells, but the database login of this application cannot read them. "
        + "If this installation belongs to a cell, set APP_INSTANCE to the name of the cell. "
        + "If there are no cells, grant the login usage on schema 'framework' and select on table 'framework.cells'.";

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

        Assert.Equal(["Critical This process stops. " + MissingRight], log.Entries);
    }

    /// <summary>A process of the old installation has the login that worked before the cells.</summary>
    [DatabaseTheory]
    [InlineData("revoke select on framework.cells from {0}", MissingRight)]
    [InlineData("revoke usage on schema framework from {0}", MissingRight)]
    [InlineData(
        "alter table framework.cells rename column status to hidden",
        "The application could not read table 'framework.cells', so there may be cells. "
        + "If this installation belongs to a cell, set APP_INSTANCE to the name of the cell. If there are no cells, run 'cell:migrate'.")]
    public Task NewProcessInDoubtIsRefused(string sql, string message) => CellApp.RunInCellAsync(async app =>
    {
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
        await CellApp.RunAsync(async app =>
        {
            await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
            var time = new ManualTimeModule();
            var web = await TenancyWebApp.StartAsync(app.Workspace, modules: [time, log]).ConfigureAwait(false);
            await using var lifetime = web.ConfigureAwait(false);
            var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres).Database!;
            var other = app.ServerOf("postgres");
            await CellApp.QueryAsync($"alter database \"{central}\" allow_connections false", other).ConfigureAwait(false);
            await CellApp.QueryAsync($"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{central}'", other).ConfigureAwait(false);

            await AdvanceUntilLoggedAsync(2).ConfigureAwait(false);
            await CellApp.QueryAsync($"alter database \"{central}\" allow_connections true", other).ConfigureAwait(false);
            await AdvanceUntilLoggedAsync(3).ConfigureAwait(false);

            Assert.False(StoppingOf(web).IsCancellationRequested);
            Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));

            Task AdvanceUntilLoggedAsync(int count) => CellApp.WaitAsync(() =>
            {
                time.Clock.Advance(Interval);
                return Task.FromResult(log.Entries.Count >= count);
            });
        }).ConfigureAwait(false);

        const string Lost = "Warning The application cannot look for cells in the central database. It continues, and tries again every 5 seconds.";
        Assert.Equal([Lost, Lost], log.Entries.Take(2));
        Assert.Equal("Information The application can look for cells again.", log.Entries.Last());
    }

    private static CancellationToken StoppingOf(TenancyWebApp web) => web.Web.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    private static Task AdvanceUntilStoppedAsync(TenancyWebApp web, ManualTimeModule time) => CellApp.WaitAsync(() =>
    {
        time.Clock.Advance(Interval);
        return Task.FromResult(StoppingOf(web).IsCancellationRequested);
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
