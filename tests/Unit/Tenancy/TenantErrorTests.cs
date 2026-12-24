using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Checks that the report limit of one tenant never hides the error of another.</summary>
public sealed class TenantErrorTests : IAsyncDisposable
{
    private static readonly Tenant A = TenancyServices.NewTenant("aa");
    private static readonly Tenant B = TenancyServices.NewTenant("bb");
    private readonly ServiceProvider services = TenancyServices.Build();
    private readonly CountingSink sink = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ITenancy Tenancy => services.GetRequiredService<ITenancy>();

    [Fact]
    public async Task ThrottleCountsTheErrorsOfEachTenantAlone()
    {
        var handler = Handler();
        for (var round = 0; round < 2; round++)
        {
            foreach (var tenant in (Tenant[])[A, B])
            {
                await Tenancy.RunAsync(tenant, _ => handler.ReportAsync(new TimeoutException(), Token));
                await handler.ReportAsync(await FailAsync(() => Tenancy.RunAsync(tenant, static _ => throw new TimeoutException())), Token);
            }

            await handler.ReportAsync(new TimeoutException(), Token);
        }

        Assert.Equal(3, sink.Count);
    }

    [Fact]
    public async Task ErrorBelongsToTheInnermostTenant()
    {
        var handler = Handler();
        await handler.ReportAsync(await FailAsync(() => Tenancy.RunAsync(A, _ => Tenancy.RunAsync(B, static _ => throw new TimeoutException()))), Token);
        await Tenancy.RunAsync(A, _ => handler.ReportAsync(new TimeoutException(), Token));
        await Tenancy.RunAsync(B, _ => handler.ReportAsync(new TimeoutException(), Token));

        Assert.Equal(2, sink.Count);
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private static async Task<Exception> FailAsync(Func<Task> work) => (await Record.ExceptionAsync(work).ConfigureAwait(false))!;

    private ExceptionHandler Handler() => new(
        new ExceptionConfiguration()
            .Map<TimeoutException, InvalidOperationException>(static error => new InvalidOperationException("mapped", error))
            .Throttle(static _ => ExceptionThrottle.PerMinute(1)),
        sinks: [sink]);

    private sealed class CountingSink : IExceptionReportSink
    {
        internal int Count { get; private set; }

        public Task ReportAsync(
            Exception exception, LogLevel level, IReadOnlyDictionary<string, object?> context, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.CompletedTask;
        }
    }
}
