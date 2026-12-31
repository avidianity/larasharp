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
        using var fixture = new Fixture();
        var recorder = new ChannelTests.Recorder();
        var log = fixture.CreateLog().Build(recorder, Severity.Debug);
        using var services = new ServiceCollection().AddScoped(_ => log).BuildServiceProvider();
        using var sink = new ExceptionLogSink(services.GetRequiredService<IServiceScopeFactory>());
        Exception? thrown = null;
        try
        {
            ThrowWithSecret();
        }
        catch (InvalidOperationException error)
        {
            thrown = error;
        }

        await sink.ReportAsync(thrown!, LogLevel.Error, new Dictionary<string, object?>(), TestContext.Current.CancellationToken);
        var entry = Assert.Single(recorder.Entries);
        Assert.Contains("System.InvalidOperationException", entry.Json, StringComparison.Ordinal);
        Assert.Contains(nameof(ThrowWithSecret), entry.Json, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-token-value", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("db-pass-123", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("url-pass-456", entry.Json, StringComparison.Ordinal);
    }

    private static void ThrowWithSecret() =>
        throw new InvalidOperationException("Bearer super-secret-token-value Password=db-pass-123;https://alice:url-pass-456@db.internal/app");
}
