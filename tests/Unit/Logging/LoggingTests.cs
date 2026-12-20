using Larasharp.Framework.Telemetry;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Tests.Support.Core;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class LoggingTests
{
    [Fact(DisplayName = "LS-003__exporter")]
    public void TelemetryUsesTheOtlpExporter()
    {
        var dependencies = typeof(TelemetryProvider).Assembly.GetReferencedAssemblies();
        Assert.Contains(dependencies, assembly => assembly.Name == "OpenTelemetry.Exporter.OpenTelemetryProtocol");
    }

    [Fact(DisplayName = "LS-003__logging")]
    public async Task DailyRotationAndTrace()
    {
        using var fixture = new Fixture();
        using var trace = new Activity("test");
        trace.Start();
        var log = fixture.CreateLog();
        var token = TestContext.Current.CancellationToken;
        log.ShareContext("tenant", "shared");
        log.WithStatus(201);
        log.WithContext("unknown", 201);
        log.WithContext("operation", "local");
        log.WithContext("credential", fixture.Config.Database.Password);
        log.WithContext("requestBody", "payload");
        foreach (var severity in Enum.GetValues<Severity>())
            await log.WriteAsync(severity, "sample", token);
        var path = Path.Combine(fixture.Root, "larasharp-2031-02-02.log");
        var lines = await File.ReadAllLinesAsync(path, token);
        Assert.Equal(7, lines.Length);
        Assert.Contains(trace.TraceId.ToString(), lines[0], StringComparison.Ordinal);
        Assert.Contains("\"status\":\"201\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"unknown\":\"***\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("caller", lines[0], StringComparison.Ordinal);
        Assert.Contains("local", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("payload", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("change-me", lines[0], StringComparison.Ordinal);
        log.Channel("single").WithContext("operation", "import");
        await log.Channel("single").WriteAsync(Severity.Info, "sample", token);
        var single = await File.ReadAllTextAsync(Path.Combine(fixture.Root, "larasharp.log"), token);
        Assert.Contains("import", single, StringComparison.Ordinal);
        Assert.Contains("shared", single, StringComparison.Ordinal);
        Assert.DoesNotContain("local", single, StringComparison.Ordinal);
        fixture.Clock.Advance(TimeSpan.FromDays(14));
        await log.WriteAsync(Severity.Error, "next", token);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "larasharp-2031-02-16.log")));
    }

    [Fact]
    public async Task RedactsApiKeyHeadersInSharedAndLocalContext()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();
        var token = TestContext.Current.CancellationToken;
        log.ShareContext("X-API-Key", "shared-credential");
        var channel = log.Channel("single");
        channel.WithContext("api-key", "local-credential");
        await channel.WriteAsync(Severity.Info, "sample", token);
        var line = await File.ReadAllTextAsync(Path.Combine(fixture.Root, "larasharp.log"), token);
        Assert.Contains("\"X-API-Key\":\"***\"", line, StringComparison.Ordinal);
        Assert.Contains("\"api-key\":\"***\"", line, StringComparison.Ordinal);
        Assert.DoesNotContain("credential", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChannelOverridesAndPail()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        await File.AppendAllTextAsync(fixture.PathName, "LOG_DAILY_LEVEL=error\nLOG_SINGLE_LEVEL=debug\n", token);
        var config = ApplicationOptions.Load(fixture.PathName);
        var log = new Log(config.Log, fixture.Clock, fixture.Files, new("id", "build", "client", null));
        await log.Channel("null").WriteAsync(Severity.Alert, "ignored", token);
        await log.WriteAsync(Severity.Info, "filtered", token);
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "*.log"));
        await log.Channel("single").WriteAsync(Severity.Debug, "debug", token);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "larasharp.log")));
        await log.WriteAsync(Severity.Error, "visible", token);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var writer = new StopAfterLine(source);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Files.PailAsync(writer, source.Token));
        Assert.Contains("visible", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PailDrainsPreviousDayAcrossMidnightUsingApplicationClock()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var log = fixture.CreateLog();
        await log.WriteAsync(Severity.Info, "day_one_first", token);

        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        var seenFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writer = new RecordingWriter(source, seenFirst, seenSecond, "day_two_first");
        var advance = AdvanceAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Files.PailAsync(writer, source.Token));
        await advance.ConfigureAwait(true);
        var output = writer.ToString();
        Assert.Contains("day_one_first", output, StringComparison.Ordinal);
        Assert.Contains("day_one_late", output, StringComparison.Ordinal);
        Assert.Contains("day_two_first", output, StringComparison.Ordinal);

        async Task AdvanceAsync()
        {
            await seenFirst.Task.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(true);
            await log.WriteAsync(Severity.Info, "day_one_late", token).ConfigureAwait(true);
            fixture.Clock.Advance(TimeSpan.FromHours(1));
            await log.WriteAsync(Severity.Info, "day_two_first", token).ConfigureAwait(true);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (!seenSecond.Task.IsCompleted)
            {
                fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
                await Task.Delay(1, deadline.Token).ConfigureAwait(true);
            }
        }
    }

    private sealed class RecordingWriter(
        CancellationTokenSource source, TaskCompletionSource first, TaskCompletionSource stop, string stopOn)
        : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken).ConfigureAwait(false);
            first.TrySetResult();
            if (buffer.Span.Contains(stopOn, StringComparison.Ordinal))
            {
                stop.TrySetResult();
                await source.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class StopAfterLine(CancellationTokenSource source) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken).ConfigureAwait(false);
            await source.CancelAsync().ConfigureAwait(false);
        }
    }
}
