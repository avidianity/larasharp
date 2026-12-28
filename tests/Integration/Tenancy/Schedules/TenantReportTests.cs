using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using System.Collections.Concurrent;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

[Trait("Category", "Integration")]
public sealed class TenantReportTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    [DatabaseTheory, InlineData("pgsql")]
    public Task JobsAndTasksUseTheConfiguredChannelAndSeparateThrottleBuckets(string database)
    {
        var reports = new Reports();
        return TenantQueue.RunAsync(database, "database", async queue =>
        {
            queue.Schedule().Call("task", _ => throw new IOException("task broke")).PerTenant();
            foreach (var code in Codes)
                await queue.DispatchAsync(code, new TenantJob { Name = "job", Failures = 5 }, new TenantJob { Name = "job", Failures = 5 }).ConfigureAwait(false);
            await queue.DrainAsync().ConfigureAwait(false);
            await queue.RunScheduleAsync().ConfigureAwait(false);
            await queue.AdvanceAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            await queue.RunScheduleAsync().ConfigureAwait(false);
            Assert.Equal(["aa:job", "aa:task", "bb:job", "bb:task"], reports.Entries.Order(StringComparer.Ordinal));
        }, reports);
    }

    private sealed class Reports : IServiceProviderModule
    {
        internal ConcurrentQueue<string> Entries { get; } = new();

        public void Register(IServiceCollection services)
        {
            services.AddSingleton<Action<ExceptionConfiguration>>(config =>
                config.Throttle(error => ExceptionThrottle.PerHour(1, error.Message)));
            services.AddKeyedSingleton<ILogDriver>("null", (provider, _) => new Driver(provider, Entries));
        }
    }

    private sealed class Driver(IServiceProvider services, ConcurrentQueue<string> entries) : ILogDriver
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            if (entry.EventName == "exception.reported")
            {
                var code = services.GetRequiredService<ITenancy>().Current?.Code;
                var source = entry.Json.Contains("job broke", StringComparison.Ordinal) ? "job" : "task";
                entries.Enqueue($"{code}:{source}");
            }
            return Task.CompletedTask;
        }
    }
}
