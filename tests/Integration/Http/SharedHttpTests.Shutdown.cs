using Larasharp.Tests.Integration.Tenancy.Cells;
using Larasharp.Tests.Support.Http;
using StackExchange.Redis;
using System.Diagnostics;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Integration.Http;

public sealed partial class SharedHttpTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownWaitsForUncertainRedisClaims(bool recover)
    {
        var address = Environment.GetEnvironmentVariable("DRIVER_REDIS");
        Assert.SkipWhen(string.IsNullOrEmpty(address), "Requires disposable Redis");
        var settings = ConfigurationOptions.Parse(address!);
        var endpoint = Assert.IsType<IPEndPoint>(settings.EndPoints.Single());
        var proxy = new StallingProxy(endpoint.Address.ToString(), endpoint.Port);
        await using var lifetime = proxy.ConfigureAwait(true);
        settings.EndPoints.Clear();
        settings.EndPoints.Add(IPAddress.Loopback, proxy.Port);

        await WithHostsAsync("redis", async (first, second) =>
        {
            using var left = await first.StartClientAsync().ConfigureAwait(true);
            using var right = await second.StartClientAsync().ConfigureAwait(true);
            using var warm = await left.SendJsonAsync(HttpMethod.Post, Path, Body, "warm").ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.Created, warm.StatusCode);
            var token = TestApi.Cancellation;
            var keys = Enumerable.Range(0, 4).Select(i => "claim" + i).ToArray();
            using var log = new LogCapture(LogLevel.Warning);
            first.Service<ILoggerFactory>().AddProvider(log);
            proxy.PauseReplies();
            var timer = Stopwatch.StartNew();
            var resume = recover ? ResumeAsync(proxy, token) : Task.CompletedTask;
            var blocked = await Task.WhenAll(keys.Select(key => left.SendJsonAsync(HttpMethod.Post, Path, Body, key))).ConfigureAwait(true);
            foreach (var response in blocked)
            {
                using (response)
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }
            var firstTime = timer.ElapsedMilliseconds;
            timer.Restart();
            try
            {
                await first.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(14), token).ConfigureAwait(true);
            }
            finally
            {
                if (!recover)
                    proxy.Resume();
            }
            var stop = timer.ElapsedMilliseconds;
            var output = TestContext.Current.TestOutputHelper!;
            if (!recover)
            {
                output.WriteLine($"Unreachable Redis stop {stop} ms");
                Assert.InRange(stop, 9500, 14000);
                Assert.Single(log.Errors, line => line.Contains("4 uncertain idempotency claims", StringComparison.Ordinal));
                return;
            }
            Assert.DoesNotContain(log.Errors, line => line.Contains("Shutdown timed out", StringComparison.Ordinal));
            await first.DisposeAsync().ConfigureAwait(true);
            await resume.ConfigureAwait(true);
            timer.Restart();
            var retries = await Task.WhenAll(keys.Select(key => right.SendJsonAsync(HttpMethod.Post, Path, Body, key))).ConfigureAwait(true);
            var actions = second.Service<WidgetStore>().Handled;
            output.WriteLine($"First four 503 in {firstTime} ms, stop {stop} ms, retries {string.Join(',', retries.Select(r => (int)r.StatusCode))} in {timer.ElapsedMilliseconds} ms, actions {actions}");
            foreach (var response in retries)
            {
                using (response)
                    Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            }
            Assert.Equal(keys.Length, actions);
            timer.Restart();
            await second.StopAsync(token).ConfigureAwait(true);
            output.WriteLine($"Idle stop {timer.ElapsedMilliseconds} ms");
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2));
        }, _ => settings.ToString(includePassword: true)).ConfigureAwait(true);
    }

    private static async Task ResumeAsync(StallingProxy proxy, CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(6500), token).ConfigureAwait(false);
        proxy.Resume();
    }
}
