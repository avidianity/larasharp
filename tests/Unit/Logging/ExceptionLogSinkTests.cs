using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class ExceptionLogSinkTests
{
    [Theory]
    [InlineData(LogLevel.Critical, Severity.Critical)]
    [InlineData(LogLevel.Error, Severity.Error)]
    [InlineData(LogLevel.Warning, Severity.Warning)]
    [InlineData(LogLevel.Information, Severity.Info)]
    [InlineData(LogLevel.Debug, Severity.Debug)]
    [InlineData(LogLevel.Trace, Severity.Debug)]
    public async Task ReportsResolvedLevelAndProtectsExceptionField(LogLevel level, Severity severity)
    {
        using var fixture = new Fixture();
        var recorder = new ChannelTests.Recorder();
        var log = fixture.CreateLog().Build(recorder, Severity.Debug);
        using var services = new ServiceCollection().AddScoped(_ => log).BuildServiceProvider();
        using var sink = new ExceptionLogSink(services.GetRequiredService<IServiceScopeFactory>());
        var context = new Dictionary<string, object?>
        {
            ["exception"] = "overwritten",
            ["operation"] = "import",
            ["password"] = "hidden",
            ["empty"] = null,
        };
        var error = new InvalidOperationException("private");
        var token = TestContext.Current.CancellationToken;
        await sink.ReportAsync(error, LogLevel.None, context, token);
        await sink.ReportAsync(error, level, context, token);
        var entry = Assert.Single(recorder.Entries);
        Assert.Equal(severity, entry.Level);
        Assert.Contains("System.InvalidOperationException: private", entry.Json, StringComparison.Ordinal);
        Assert.Contains("import", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("overwritten", entry.Json, StringComparison.Ordinal);

        using var output = new StringWriter();
        using var stream = new StreamLogDriver(output);
        await stream.WriteAsync(entry, token);
        Assert.Equal(entry.Json, output.ToString().Trim());
    }

    [Fact]
    public async Task ThrownExceptionIncludesStackTraceWithoutRawMessageSecrets()
    {
        Exception? thrown = null;
        try
        {
            ThrowWithSecret();
        }
        catch (InvalidOperationException error)
        {
            thrown = error;
        }

        var entry = await ReportSingleAsync(thrown!);
        Assert.Contains("System.InvalidOperationException", entry.Json, StringComparison.Ordinal);
        Assert.Contains(nameof(ThrowWithSecret), entry.Json, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-token-value", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("db-pass-123", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("url-pass-456", entry.Json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"password":"json-pass-1","api_key": "json-key-2"} password="quoted pass 3" token='single-quoted-4'""", "json-pass-1", "json-key-2", "quoted pass 3", "single-quoted-4")]
    [InlineData("""{"password": "foo\"bar"} token='abc\'def'""", "foo", "bar", "abc", "def")]
    [InlineData("private_key=\"-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBg\"", "BEGIN PRIVATE KEY")]
    [InlineData("password=\"truncated-secret token='single-truncated", "truncated-secret", "single-truncated")]
    [InlineData("""{\"password\":\"s3cr3t\",\"access_token\":\"eyJ123\"}""", "s3cr3t", "eyJ123")]
    [InlineData("""{\"password\":\"foo\\\"bar\",\"token\":\"baz\"}""", "foo", "bar", "baz")]
    public async Task RedactsStructuredQuotedAndEscapedSecretsInExceptionText(string message, params string[] secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var entry = await ReportSingleAsync(new InvalidOperationException(message));
        Assert.Contains("[REDACTED]", entry.Json, StringComparison.Ordinal);
        foreach (var secret in secrets)
            Assert.DoesNotContain(secret, entry.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedactsMultilinePemBlocksInExceptionText()
    {
        const string dashes = "-----";
        var pem = $"private_key=\"{dashes}BEGIN PRIVATE KEY{dashes}\nLINE1_SECRET\nLINE2_SECRET\n{dashes}END PRIVATE KEY{dashes}\"";
        var entry = await ReportSingleAsync(new InvalidOperationException(pem));
        Assert.Contains("[REDACTED]", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("LINE1_SECRET", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("LINE2_SECRET", entry.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportAsyncAfterDisposeDoesNotThrowObjectDisposedException()
    {
        using var fixture = new Fixture();
        var recorder = new ChannelTests.Recorder();
        var log = fixture.CreateLog().Build(recorder, Severity.Debug);
        using var services = new ServiceCollection().AddScoped(_ => log).BuildServiceProvider();
        var sink = new ExceptionLogSink(services.GetRequiredService<IServiceScopeFactory>());
        sink.Dispose();
        sink.Dispose();

        await sink.ReportAsync(new InvalidOperationException("after-dispose"), LogLevel.Error, new Dictionary<string, object?>(), TestContext.Current.CancellationToken);
        Assert.Empty(recorder.Entries);
    }

    private static async Task<LogEntry> ReportSingleAsync(Exception error)
    {
        using var fixture = new Fixture();
        var recorder = new ChannelTests.Recorder();
        var log = fixture.CreateLog().Build(recorder, Severity.Debug);
        using var services = new ServiceCollection().AddScoped(_ => log).BuildServiceProvider();
        using var sink = new ExceptionLogSink(services.GetRequiredService<IServiceScopeFactory>());
        await sink.ReportAsync(error, LogLevel.Error, new Dictionary<string, object?>(), TestContext.Current.CancellationToken).ConfigureAwait(false);
        return Assert.Single(recorder.Entries);
    }

    [Fact]
    public async Task TimedOutReportDoesNotDisposeDriverTokenWhileCancellationIsInFlight()
    {
        using var fixture = new Fixture();
        var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCallbackFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowWriteFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new StallingDriver(writeStarted, callbackStarted, callbackCompleted, allowCallbackFinish.Task, allowWriteFinish.Task);
        var log = fixture.CreateLog().Build(driver, Severity.Debug);
        using var services = new ServiceCollection().AddScoped(_ => log).BuildServiceProvider();
        using var sink = new ExceptionLogSink(services.GetRequiredService<IServiceScopeFactory>());
        using var callerCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var report = sink.ReportAsync(new InvalidOperationException("stalled"), LogLevel.Error, new Dictionary<string, object?>(), callerCts.Token);
        await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await callerCts.CancelAsync();
        await report.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        allowCallbackFinish.SetResult();
        await callbackCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        allowWriteFinish.SetResult();
    }

    private sealed class StallingDriver(
        TaskCompletionSource writeStarted,
        TaskCompletionSource callbackStarted,
        TaskCompletionSource callbackCompleted,
        Task allowCallbackFinish,
        Task allowWriteFinish) : Larasharp.Framework.Logging.Contracts.ILogDriver
    {
        public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            using var registration = cancellationToken.Register(() =>
            {
                callbackStarted.TrySetResult();
                allowCallbackFinish.GetAwaiter().GetResult();
                callbackCompleted.TrySetResult();
            });
            writeStarted.TrySetResult();
            await allowWriteFinish.ConfigureAwait(false);
        }
    }

    private static void ThrowWithSecret() =>
        throw new InvalidOperationException("Bearer super-secret-token-value Password=db-pass-123;https://alice:url-pass-456@db.internal/app");
}
