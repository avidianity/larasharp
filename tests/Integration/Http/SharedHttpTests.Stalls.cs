using Larasharp.Framework.Cache;
using Larasharp.Framework.Http;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Integration.Tenancy.Cells;
using Larasharp.Tests.Support.Http;
using Microsoft.Data.Sqlite;
using Npgsql;
using StackExchange.Redis;
using System.Diagnostics;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Integration.Http;

public sealed partial class SharedHttpTests
{
    [Fact]
    public void EqualLengthEnvironmentsHaveDifferentKeys() =>
        Assert.NotEqual(HttpCacheKeys.Prefix(new AppOptions("app", "test")), HttpCacheKeys.Prefix(new AppOptions("app", "live")));

    [Theory]
    [InlineData("database")]
    [InlineData("sqlite")]
    public Task ShortWindowsStartAtOne(string store) => WithHostsAsync(store, async (first, _) =>
    {
        var driver = Driver(first);
        var operation = new CacheOperation(Prefix(first) + "limit", "short", CacheVerb.Increment, "1", TimeSpan.FromMilliseconds(5));
        var previous = TimeSpan.MaxValue;
        for (var i = 0; i < 3000; i++)
        {
            var entry = await driver.ExecuteAsync(operation, TestApi.Cancellation).ConfigureAwait(true);
            Assert.NotNull(entry);
            if (entry.Remaining > previous)
                Assert.Equal("1", entry.Value);
            previous = entry.Remaining;
        }
    }, timeout: TimeSpan.FromMinutes(3));

    [Theory, MemberData(nameof(Stores))]
    public async Task StalledRequestsFailPromptlyAndRecover(string store)
    {
        StallingProxy? proxy = null;
        string? path = null;
        string Redirect(string address)
        {
            if (store == "sqlite")
            {
                path = System.IO.Path.ChangeExtension(address, "cache.sqlite");
                return address;
            }
            if (store == "redis")
            {
                var settings = ConfigurationOptions.Parse(address);
                var endpoint = Assert.IsType<IPEndPoint>(settings.EndPoints.Single());
                proxy = new StallingProxy(endpoint.Address.ToString(), endpoint.Port);
                settings.EndPoints.Clear();
                settings.EndPoints.Add(IPAddress.Loopback, proxy.Port);
                return settings.ToString(includePassword: true);
            }
            var database = new NpgsqlConnectionStringBuilder(address);
            proxy = new StallingProxy(database.Host!, database.Port);
            database.Host = "127.0.0.1";
            database.Port = proxy.Port;
            return database.ConnectionString;
        }

        try
        {
            await WithHostsAsync(store, async (first, second) =>
            {
                using var claims = await first.StartClientAsync().ConfigureAwait(true);
                using var limits = await second.StartClientAsync().ConfigureAwait(true);
                using var warm = await claims.SendJsonAsync(HttpMethod.Post, Path, Body, "warm").ConfigureAwait(true);
                Assert.Equal(HttpStatusCode.Created, warm.StatusCode);
                using var ready = await limits.GetPathAsync(Path).ConfigureAwait(true);
                Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
                using var file = path is null ? null : new SqliteConnection("Data Source=" + path + ";Pooling=False");
                if (file is not null)
                    await file.OpenAsync(TestApi.Cancellation).ConfigureAwait(true);
                using var write = file is null ? null : await file.BeginTransactionAsync(TestApi.Cancellation).ConfigureAwait(true);
                proxy?.Pause();
                try
                {
                    var timer = Stopwatch.StartNew();
                    var hits = Enumerable.Range(0, 4).Select(i => claims.SendJsonAsync(HttpMethod.Post, Path, Body, "stall" + i))
                        .Append(limits.GetPathAsync(Path));
                    var responses = await Task.WhenAll(hits).WaitAsync(TimeSpan.FromSeconds(4), TestApi.Cancellation).ConfigureAwait(true);
                    foreach (var response in responses)
                    {
                        using (response)
                        {
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                            var error = await TestApi.ReadAsync(response).ConfigureAwait(true);
                            Assert.Equal("The request cache is temporarily unavailable. Try again shortly.", error["message"]?.GetValue<string>());
                        }
                    }
                    if (store == "redis")
                        await Task.Delay(TimeSpan.FromMilliseconds(6500) - timer.Elapsed, TestApi.Cancellation).ConfigureAwait(true);
                }
                finally
                {
                    proxy?.Resume();
                    if (write is not null)
                        await write.RollbackAsync(TestApi.Cancellation).ConfigureAwait(true);
                }
                for (var i = 0; i < 4; i++)
                {
                    using var retry = await claims.SendJsonAsync(HttpMethod.Post, Path, Body, "stall" + i).ConfigureAwait(true);
                    Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
                }
                Assert.Equal(5, first.Service<WidgetStore>().Handled);
                using var recovered = await limits.GetPathAsync(Path).ConfigureAwait(true);
                Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            }, Redirect).ConfigureAwait(true);
        }
        finally
        {
            if (proxy is not null)
                await proxy.DisposeAsync().ConfigureAwait(true);
        }
    }
}
