using Larasharp.Framework.Cache;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Refreshes stale cache values in the background with two tenants.</summary>
[Trait("Category", "Integration")]
public sealed class TenantCacheRefreshTests
{
    private static readonly string[] Codes = ["aa", "bb"];
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Stale = TimeSpan.FromMinutes(10);

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public Task RefreshReadsOnlyTheTenantThatAskedForIt(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            await InEachTenantAsync(services, PrepareAsync).ConfigureAwait(false);
            services.GetRequiredService<Clock>().Travel(TimeSpan.FromSeconds(15));
            await InEachTenantAsync(services, RefreshAsync).ConfigureAwait(false);
            await InEachTenantAsync(services, static async (provider, code) =>
                Assert.Equal($"secret of {code}, file of {code}, row of {code}", await ReportAsync(provider, code, null).ConfigureAwait(false))).ConfigureAwait(false);

            Assert.Null(await services.GetRequiredService<CacheManager>().Store().GetAsync("rates").ConfigureAwait(false));
        }).ConfigureAwait(false);
    });

    [DatabaseTheory, EveryDatabase]
    public Task RefreshHasItsOwnServicesAndNoTransactionOfTheCaller(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            var ended = new TaskCompletionSource();
            List<Task> refreshes = [];
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, async scoped => Assert.Equal("none", await CountAsync(scoped, null).ConfigureAwait(false))).ConfigureAwait(false);
            services.GetRequiredService<Clock>().Travel(TimeSpan.FromSeconds(15));
            foreach (var code in Codes)
            {
                await TenancyWorkspace.InTenantAsync(services, code, scoped => scoped.GetRequiredService<IDatabaseConnection>().TransactionAsync(async _ =>
                {
                    await AddRowAsync(scoped, code).ConfigureAwait(false);
                    Assert.Equal("none", await CountAsync(scoped, refreshes.Add).ConfigureAwait(false));
                }, cancellationToken: Token)).ConfigureAwait(false);
            }

            ended.SetResult();
            await Task.WhenAll(refreshes).WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(false);
            Assert.Equal(2, refreshes.Count);
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, async scoped => Assert.Equal($"row of {code}", await CountAsync(scoped, null).ConfigureAwait(false))).ConfigureAwait(false);

            Task<string> CountAsync(IServiceProvider caller, Action<Task>? onRefresh) => caller.GetRequiredService<CacheStore>().FlexibleAsync("rows", Fresh, Stale, async scoped =>
            {
                Assert.NotSame(caller, scoped);
                Assert.Null(AmbientTransaction.Current);
                if (onRefresh is not null)
                    await ended.Task.ConfigureAwait(false);
                return await scoped.GetRequiredService<IDatabaseConnection>().ScalarAsync<string>($"select name from items", Token).ConfigureAwait(false) ?? "none";
            }, onBackgroundRefresh: onRefresh);
        }).ConfigureAwait(false);
    });

    [Fact]
    public Task FailedRefreshIsLoggedAndTheNextOneWorks() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        using var logs = new LogCapture();
        var reports = new RefreshReports();
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
            await PrepareAsync(scoped, "aa").ConfigureAwait(false);
            services.GetRequiredService<Clock>().Travel(TimeSpan.FromSeconds(15));
            Task? refresh = null;
            Assert.Equal("old", await scoped.GetRequiredService<CacheStore>()
                .FlexibleAsync<string>("report", Fresh, Stale, static () => throw new TimeoutException(), onBackgroundRefresh: started => refresh = started).ConfigureAwait(false));
            await refresh!.ConfigureAwait(false);
            Assert.Equal(["Background refresh of cache key report failed."], logs.Errors);

            await RefreshAsync(scoped, "aa").ConfigureAwait(false);
            Assert.Equal("secret of aa, file of aa, row of aa", await ReportAsync(scoped, "aa", null).ConfigureAwait(false));
            Assert.Single(logs.Errors);
            Assert.IsType<TimeoutException>(Assert.Single(reports.Errors));
        }), reports).ConfigureAwait(false);
    });

    private sealed class RefreshReports : IServiceProviderModule
    {
        internal List<Exception> Errors { get; } = [];

        public void Register(IServiceCollection services) => services.AddSingleton<Action<ExceptionConfiguration>>(
            config => config.Report<Exception>(Errors.Add).Stop());
    }

    private static Task<int> AddRowAsync(IServiceProvider scoped, string code) =>
        scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync($"insert into items (id, name) values ({"1"}, {$"row of {code}"})", Token);

    private static async Task PrepareAsync(IServiceProvider scoped, string code)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes($"file of {code}"));
        await scoped.GetRequiredService<StorageDisk>().PutAsync("rates.txt", content, cancellationToken: Token).ConfigureAwait(false);
        await AddRowAsync(scoped, code).ConfigureAwait(false);
        await scoped.GetRequiredService<CacheStore>().FlexibleAsync("report", Fresh, Stale, static () => Task.FromResult("old")).ConfigureAwait(false);
    }

    private static async Task RefreshAsync(IServiceProvider scoped, string code)
    {
        Task? refresh = null;
        Assert.Equal("old", await ReportAsync(scoped, code, started => refresh = started).ConfigureAwait(false));
        await refresh!.WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(false);
    }

    private static Task<string> ReportAsync(IServiceProvider scoped, string code, Action<Task>? onRefresh) =>
        scoped.GetRequiredService<CacheStore>().FlexibleAsync("report", Fresh, Stale, () => ComposeAsync(scoped, code), onBackgroundRefresh: onRefresh);

    private static async Task<string> ComposeAsync(IServiceProvider scoped, string code)
    {
        var rates = await scoped.GetRequiredService<CacheManager>().Store().RememberAsync("rates", Stale, () => Task.FromResult($"secret of {code}")).ConfigureAwait(false);
        var content = await scoped.GetRequiredService<FilesystemManager>().Disk().GetAsync("rates.txt", Token).ConfigureAwait(false);
        using var reader = new StreamReader(content!);
        var row = await scoped.GetRequiredService<IDatabaseConnection>().ScalarAsync<string>($"select name from items", Token).ConfigureAwait(false);
        return $"{rates}, {await reader.ReadToEndAsync(Token).ConfigureAwait(false)}, {row}";
    }

    private static async Task InEachTenantAsync(IServiceProvider services, Func<IServiceProvider, string, Task> action)
    {
        foreach (var code in Codes)
            await TenancyWorkspace.InTenantAsync(services, code, scoped => action(scoped, code)).ConfigureAwait(false);
    }
}
