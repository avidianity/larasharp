using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Telemetry;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Logging;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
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
        log.WithContext("credential", fixture.Config.Settings.Get<PostgresSettings>().Password);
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
    public async Task RedactsCookieCredentialPrivateKeyAndPassphraseInContext()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();
        var token = TestContext.Current.CancellationToken;
        var channel = log.Channel("single");
        channel.WithContext("session_cookie", "raw-cookie-val");
        channel.WithContext("user_credential", "raw-cred-val");
        channel.WithContext("ssh_private_key", "raw-key-val");
        channel.WithContext("key_passphrase", "raw-pass-val");
        await channel.WriteAsync(Severity.Info, "sample", token);
        var line = await File.ReadAllTextAsync(Path.Combine(fixture.Root, "larasharp.log"), token);
        Assert.Contains("\"session_cookie\":\"***\"", line, StringComparison.Ordinal);
        Assert.Contains("\"user_credential\":\"***\"", line, StringComparison.Ordinal);
        Assert.Contains("\"ssh_private_key\":\"***\"", line, StringComparison.Ordinal);
        Assert.Contains("\"key_passphrase\":\"***\"", line, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChannelOverridesAndPail()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var log = await CreateLogWithSettingsAsync(fixture, "LOG_DAILY_LEVEL=error\nLOG_SINGLE_LEVEL=debug\n", token);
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
        var output = await PailAcrossRolloverAsync(fixture, "day_two_first", async () =>
        {
            await log.WriteAsync(Severity.Info, "day_one_late", token).ConfigureAwait(true);
            fixture.Clock.Freeze(fixture.Clock.Now().AddHours(1));
            await log.WriteAsync(Severity.Info, "day_two_first", token).ConfigureAwait(true);
        }, token);
        Assert.All(["day_one_first", "day_one_late", "day_two_first"], expected => Assert.Contains(expected, output, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PailToleratesDeletedPreviousDayFileWhenRetentionIsOneDay()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var log = await CreateLogWithSettingsAsync(fixture, "\nLOG_DAILY_DAYS=1\n", token);
        await log.WriteAsync(Severity.Info, "day_one_only", token);
        var output = await PailAcrossRolloverAsync(fixture, "day_two_entry", async () =>
        {
            fixture.Clock.Freeze(fixture.Clock.Now().AddDays(1));
            await log.WriteAsync(Severity.Info, "day_two_entry", token).ConfigureAwait(true);
        }, token);
        Assert.All(["day_one_only", "day_two_entry"], expected => Assert.Contains(expected, output, StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "larasharp-2031-02-02.log")));
    }

    [Fact]
    public async Task PailDailyDrainsIntermediateDaysAcrossMultiDayJump()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();
        await log.WriteAsync(Severity.Info, "day_one_entry", TestContext.Current.CancellationToken);
        var entries = new[] { "day_two_entry", "day_three_entry" };
        var output = await PailAcrossRolloverAsync(fixture, entries[^1], async () =>
        {
            foreach (var entry in entries)
            {
                fixture.Clock.Freeze(fixture.Clock.Now().AddDays(1));
                await log.WriteAsync(Severity.Info, entry, TestContext.Current.CancellationToken).ConfigureAwait(true);
            }
        }, TestContext.Current.CancellationToken);
        Assert.Contains("day_one_entry", output, StringComparison.Ordinal);
        foreach (var entry in entries)
            Assert.Contains(entry, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PailResetsOffsetWhenFileDeletedAndRecreated()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        using var files = new LogFiles(fixture.Root, fixture.Clock, singleFile: true);
        var logPath = Path.Combine(fixture.Root, "larasharp.log");
        await File.WriteAllTextAsync(logPath, "first_event_line_one\n", token);

        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(TimeSpan.FromSeconds(2));
        var seenFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenRecreated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writer = new RecordingWriter(source, seenFirst, seenRecreated, "recreated_line_two");

        var driver = DriveAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.PailAsync(writer, source.Token));
        await driver.ConfigureAwait(true);
        var output = writer.ToString();
        Assert.Contains("recreated_line_one", output, StringComparison.Ordinal);
        Assert.Contains("recreated_line_two", output, StringComparison.Ordinal);

        async Task DriveAsync()
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await seenFirst.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);
            File.Delete(logPath);
            fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
            await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);
            await File.WriteAllTextAsync(logPath, "recreated_line_one\nrecreated_line_two\n", deadline.Token).ConfigureAwait(false);
            while (!seenRecreated.Task.IsCompleted)
            {
                fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
                await Task.Delay(1, deadline.Token).ConfigureAwait(false);
            }
        }
    }

    private static async Task WaitForTimerAsync(Larasharp.Framework.Support.Clock clock, CancellationToken token)
    {
        while (clock.PendingTimerCount == 0)
            await Task.Delay(1, token).ConfigureAwait(false);
    }

    private static async Task<Log> CreateLogWithSettingsAsync(Fixture fixture, string settings, CancellationToken token)
    {
        await File.AppendAllTextAsync(fixture.PathName, settings, token).ConfigureAwait(false);
        var config = ApplicationOptions.Load(fixture.PathName);
        return new Log(config.Settings.Get<LogOptions>(), fixture.Clock, fixture.Files, new("id", "build", "client", null));
    }

    private static async Task<string> PailAcrossRolloverAsync(
        Fixture fixture, string stopEvent, Func<Task> triggerRollover, CancellationToken token)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(TimeSpan.FromSeconds(2));
        var seenFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writer = new RecordingWriter(source, seenFirst, seenSecond, stopEvent);
        var advance = AdvanceAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Files.PailAsync(writer, source.Token)).ConfigureAwait(false);
        await advance.ConfigureAwait(false);
        Assert.True(seenSecond.Task.IsCompletedSuccessfully);
        return writer.ToString();

        async Task AdvanceAsync()
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, source.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await seenFirst.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);
                await triggerRollover().ConfigureAwait(false);
                while (!seenSecond.Task.IsCompleted)
                {
                    await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);
                    fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(1, deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
            }
        }
    }

    [Fact]
    public async Task PailTailsSingleFileWhenSingleChannelIsConfigured()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        await File.AppendAllTextAsync(fixture.PathName, "\nLOG_CHANNEL=single\n", token);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = fixture.Root });
        FrameworkProviders.Register(builder.Services, ApplicationOptions.Load(fixture.PathName), Application.Configure(), []);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        var files = host.Services.GetRequiredService<LogFiles>();
        await log.WriteAsync(Severity.Info, "single_channel_event", token);

        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(TimeSpan.FromSeconds(2));
        using var writer = new StopAfterLine(source);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.PailAsync(writer, source.Token));
        Assert.Contains("single_channel_event", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PailWaitsForNewlineBeforeEmittingPartialUtf8AndCrlfLines()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        using var files = new LogFiles(fixture.Root, fixture.Clock, singleFile: true);
        var logPath = Path.Combine(fixture.Root, "larasharp.log");

        // Write one complete CRLF line followed by an incomplete line ending mid-UTF-8 character ('é' = 0xC3 0xA9).
        var firstPart = "first_line\r\ncaf"u8.ToArray().Concat(new byte[] { 0xC3 }).ToArray();
        await File.WriteAllBytesAsync(logPath, firstPart, token);

        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        var seenFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenFinal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var emitted = new List<string>();
        using var writer = new CollectingWriter(source, seenFirst, seenFinal, "second_complete", emitted);

        var driver = DriveAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.PailAsync(writer, source.Token));
        await driver.ConfigureAwait(true);

        Assert.True(seenFinal.Task.IsCompletedSuccessfully);
        Assert.Equal(["first_line", "café 🚀", "second_complete"], emitted);

        async Task DriveAsync()
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, source.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await seenFirst.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);

                // Poll once more while the trailing line is still incomplete; nothing new should be emitted.
                fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
                await WaitForTimerAsync(fixture.Clock, deadline.Token).ConfigureAwait(false);

                var secondPart = new byte[] { 0xA9 }.Concat(" 🚀\r\nsecond_complete\n"u8.ToArray()).ToArray();
                using (var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    await stream.WriteAsync(secondPart, deadline.Token).ConfigureAwait(false);

                while (!seenFinal.Task.IsCompleted)
                {
                    while (fixture.Clock.PendingTimerCount == 0 && !seenFinal.Task.IsCompleted)
                        await Task.Delay(1, deadline.Token).ConfigureAwait(false);
                    if (seenFinal.Task.IsCompleted)
                        break;
                    fixture.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(1, deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
            }
        }
    }

    private sealed class CollectingWriter(
        CancellationTokenSource source, TaskCompletionSource first, TaskCompletionSource stop, string stopOn, List<string> lines)
        : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            var text = buffer.ToString();
            lines.Add(text);
            await base.WriteLineAsync(buffer, cancellationToken).ConfigureAwait(false);
            first.TrySetResult();
            if (text.Contains(stopOn, StringComparison.Ordinal))
            {
                stop.TrySetResult();
                await source.CancelAsync().ConfigureAwait(false);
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
