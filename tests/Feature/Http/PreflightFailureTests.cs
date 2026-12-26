using Larasharp.App.Bootstrap;
using Larasharp.Tests.Support.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class PreflightFailureTests
{
    private const string Secret = "db.internal:5432 for user \"payroll\"";

    [Fact]
    public async Task TheErrorNamesTheReasonAndCarriesTheCause()
    {
        var cause = new IOException(Secret);
        var failure = await StartAsync(("database", _ => HealthCheckResult.Unhealthy("The server refused the login.", cause)));
        Assert.Equal("Startup checks failed:\n- database: The server refused the login.", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public async Task TheMessageOfAnUncaughtExceptionIsNotShown()
    {
        var cause = new IOException(Secret);
        var failure = await StartAsync(("custom", _ => throw cause));
        Assert.Equal("Startup checks failed:\n- custom: IOException. The log has the details.", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public async Task ACheckThatRunsOutOfTimeIsNamed()
    {
        var failure = await StartAsync(("slow", token =>
        {
            token.WaitHandle.WaitOne();
            throw new OperationCanceledException(Secret, token);
        }));
        Assert.Equal(
            "Startup checks failed:\n- slow: No answer in time. Check that the service runs, and check its address and its login in the settings.",
            failure.Message);
        Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException);
    }

    [Fact]
    public async Task EveryFailedCheckIsListedWithItsCause()
    {
        var first = new IOException("first");
        var second = new TimeoutException("second");
        var failure = await StartAsync(
            ("redis", _ => HealthCheckResult.Unhealthy("No answer.", second)),
            ("good", _ => HealthCheckResult.Healthy()),
            ("filesystem", _ => HealthCheckResult.Unhealthy()),
            ("database", _ => HealthCheckResult.Degraded("Slow.", first)));
        Assert.Equal("Startup checks failed:\n- database: Slow.\n- filesystem: The check gave no reason.\n- redis: No answer.", failure.Message);
        Assert.Equal([first, second], Assert.IsType<AggregateException>(failure.InnerException).InnerExceptions);
    }

    private static async Task<InvalidOperationException> StartAsync(params (string Name, Func<CancellationToken, HealthCheckResult> Run)[] checks)
    {
        var app = Application.Configure().CreateWeb(["--Logging:LogLevel:Default=None"], Widgets.Setup(services: services =>
        {
            foreach (var (name, run) in checks)
                services.AddHealthChecks().AddCheck(name, run, timeout: TimeSpan.FromMilliseconds(200));
        }));
        await using var lifetime = app.ConfigureAwait(false);
        app.Urls.Add("http://127.0.0.1:0");
        return await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(TestApi.Cancellation)).ConfigureAwait(false);
    }
}
