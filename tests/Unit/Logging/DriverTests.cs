using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Notifications;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class DriverTests
{
    [Theory]
    [InlineData("otel")]
    [InlineData("opentelemetry")]
    public async Task TelemetryAliasesRequireAnExporter(string name)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var channel = fixture.CreateLog().Channel(name);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => channel.WriteAsync(Severity.Error, "probe", token));
        Assert.Equal("Missing telemetry exporter.", error.Message);
        var exporter = new CapturingLogger();
        var log = new Log(fixture.Config.Settings.Get<LogOptions>(), fixture.Clock, fixture.Files, new("id", "build", "client", null), exporter);
        await log.Channel(name).WriteAsync(Severity.Error, "probe", token);
        Assert.Contains("probe", Assert.Single(exporter.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StandaloneLoggerRejectsUnsupportedChannelsAndInvalidEvents()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentOutOfRangeException>(() => log.Channel("missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => log.WriteAsync(Severity.Error, "bad event", token));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            log.Channel("slack").WriteAsync(Severity.Error, "probe", token));
        Assert.Contains("slack", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "*.log"));
    }
}
