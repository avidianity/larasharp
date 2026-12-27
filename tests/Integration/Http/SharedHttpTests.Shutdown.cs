using Microsoft.Extensions.Hosting;
using Larasharp.Framework.Http.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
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
    public Task DrainingRequestsSaveTheirResponses(bool concurrent)
    {
        var pause = new PauseResult();
        return WithHostsAsync("redis", async (first, second) =>
        {
            using var left = await first.StartClientAsync().ConfigureAwait(true);
            using var right = await second.StartClientAsync().ConfigureAwait(true);
            var stopping = pause.StopDuringResultAsync(first, TestApi.Cancellation);
            using var response = await left.SendJsonAsync(HttpMethod.Post, Path, Body, "drain").ConfigureAwait(true);
            await stopping.ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var retry = await right.SendJsonAsync(HttpMethod.Post, Path, Body, "drain").ConfigureAwait(true);
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
            Assert.True(retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
            Assert.Equal(0, second.Service<WidgetStore>().Handled);
        }, configure: services =>
        {
            services.Configure<HostOptions>(options => options.ServicesStopConcurrently = concurrent);
            services.Configure<MvcOptions>(options => options.Filters.Add(pause));
        });
    }

    private sealed class PauseResult : IAsyncResultFilter
    {
        private readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal async Task StopDuringResultAsync(WebApplication app, CancellationToken token)
        {
            await Started.Task.WaitAsync(token).ConfigureAwait(false);
            var stopping = app.StopAsync(token);
            Resume.SetResult();
            await stopping.ConfigureAwait(false);
            Assert.Equal(1, app.Service<WidgetStore>().Handled);
        }

        public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
        {
            Started.TrySetResult();
            await Resume.Task.WaitAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);
            await next().ConfigureAwait(false);
        }
    }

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
                await first.StopAsync(token).ConfigureAwait(true);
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
                Assert.True(stop >= 9500);
                Assert.Single(log.Errors, line => line.Contains("4 uncertain idempotency claims", StringComparison.Ordinal));
                return;
            }
            Assert.DoesNotContain(log.Errors, line => line.Contains("uncertain idempotency claims", StringComparison.Ordinal));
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
            second.Service<ILoggerFactory>().AddProvider(log);
            await second.StopAsync(token).ConfigureAwait(true);
            output.WriteLine($"Idle stop {timer.ElapsedMilliseconds} ms");
            Assert.DoesNotContain(log.Errors, line => line.Contains("uncertain idempotency claims", StringComparison.Ordinal));
        }, _ => settings.ToString(includePassword: true)).ConfigureAwait(true);
    }

    private static async Task ResumeAsync(StallingProxy proxy, CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(6500), token).ConfigureAwait(false);
        proxy.Resume();
    }
}
