using Larasharp.Framework.Logging.Commands;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class LogFeaturesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ContextSnapshotsBatchOperationsPerCallContextAndExceptionsWork()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();
        var recorder = new ChannelTests.Recorder();
        var channel = log.Build(recorder, Severity.Debug);

        log.ShareContext(new Dictionary<string, object> { ["tenant"] = "acme", ["secret"] = "hidden" });
        var shared = log.SharedContext();
        Assert.Equal("acme", shared["tenant"]);
        Assert.Equal("***", shared["secret"]);

        channel.WithContext(new Dictionary<string, object> { ["a"] = "1", ["b"] = "2", ["c"] = "3" });
        channel.WithoutContext("a", "b");

        var perCall = new Dictionary<string, object> { ["c"] = "override", ["step"] = "pay", ["api_key"] = "raw" };
        await channel.With(perCall).InfoAsync("ev.with_dict", Token);
        await channel.With("inline", "val").WarningAsync("ev.with_pair", Token);
        await channel.WriteAsync(Severity.Error, "ev.per_call", perCall, Token);
        Assert.Equal(3, recorder.Entries.Count);

        var first = JsonNode.Parse(recorder.Entries[0].Json)!.AsObject();
        Assert.Equal("override", first["Context"]!["c"]!.GetValue<string>());
        Assert.Equal("pay", first["Context"]!["step"]!.GetValue<string>());
        Assert.Equal("***", first["Context"]!["api_key"]!.GetValue<string>());
        Assert.False(first["Context"]!.AsObject().ContainsKey("a"));

        var second = JsonNode.Parse(recorder.Entries[1].Json)!.AsObject();
        Assert.Equal("val", second["Context"]!["inline"]!.GetValue<string>());

        var third = JsonNode.Parse(recorder.Entries[2].Json)!.AsObject();
        Assert.Equal("pay", third["Context"]!["step"]!.GetValue<string>());

        // Per-call context does not mutate local context on subsequent writes.
        await channel.InfoAsync("ev.after", Token);
        var after = JsonNode.Parse(recorder.Entries[^1].Json)!.AsObject();
        Assert.Equal("3", after["Context"]!["c"]!.GetValue<string>());
        Assert.False(after["Context"]!.AsObject().ContainsKey("step"));
        Assert.False(after["Context"]!.AsObject().ContainsKey("inline"));

        // Clear all local and shared context.
        channel.WithoutContext();
        log.FlushSharedContext();
        Assert.Empty(log.SharedContext());

        var ex = new InvalidOperationException("sensitive detail");
        await channel.ErrorAsync("ev.err_ex", ex, Token);
        await channel.CriticalAsync("ev.crit_ex", ex, Token);
        await channel.WriteAsync(Severity.Warning, "ev.warn_ex", ex, new Dictionary<string, object> { ["phase"] = "sync" }, Token);

        var errEntry = JsonNode.Parse(recorder.Entries[^3].Json)!.AsObject();
        Assert.Equal("System.InvalidOperationException", errEntry["ExceptionType"]!.GetValue<string>());
        Assert.DoesNotContain("sensitive detail", recorder.Entries[^3].Json, StringComparison.Ordinal);
        Assert.Empty(errEntry["Shared"]!.AsObject());
        Assert.Empty(errEntry["Context"]!.AsObject());

        var warnEntry = JsonNode.Parse(recorder.Entries[^1].Json)!.AsObject();
        Assert.Equal("sync", warnEntry["Context"]!["phase"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnDemandBuildChannelsListenersAndNonHttpDiHostWork()
    {
        using var fixture = new Fixture();
        var observed = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(fixture.Config)
            .AddSingleton(fixture.Clock)
            .AddSingleton<IHostEnvironment>(new TestHostEnvironment(fixture.Root))
            .AddLogDriver<MemoryLogDriver>("mem")
            .AddLogListener<CapturingListener>()
            .AddLogListener((entry, _) =>
            {
                observed.Add($"di:{entry.EventName}");
                return ValueTask.CompletedTask;
            });
        new LoggingServiceProvider().Register(services);

        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        using var scope = provider.CreateScope();

        // Resolves cleanly without IHttpContextAccessor registered.
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        log.Listen(entry => observed.Add($"sync:{entry.EventName}"));
        log.Listen((entry, _) =>
        {
            observed.Add($"async:{entry.EventName}");
            return ValueTask.CompletedTask;
        });

        await log.Channel("mem").InfoAsync("custom.di", Token);

        var customFile = Path.Combine(fixture.Root, "nested", "custom.log");
        var single = log.BuildSingle(customFile, Severity.Warning);
        await single.InfoAsync("filtered.out", Token);
        await single.WarningAsync("custom.single", Token);
        Assert.Contains("custom.single", await File.ReadAllTextAsync(customFile, Token), StringComparison.Ordinal);
        Assert.DoesNotContain("filtered.out", observed);

        var dailyDir = Path.Combine(fixture.Root, "custom-daily");
        var daily = log.BuildDaily(dailyDir, retentionDays: 2, Severity.Debug);
        await daily.DebugAsync("custom.daily", Token);
        Assert.True(File.Exists(Path.Combine(dailyDir, "larasharp-2031-02-02.log")));

        Assert.Contains("di:custom.di", observed);
        Assert.Contains("sync:custom.single", observed);
        Assert.Contains("async:custom.daily", observed);

        Assert.Throws<ArgumentNullException>(() => log.Build(null!));
        Assert.Throws<ArgumentException>(() => log.BuildSingle(" "));
        Assert.Throws<ArgumentException>(() => log.BuildDaily(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => log.BuildDaily(dailyDir, 0));
    }

    [Fact]
    public async Task PreservesDerivedContextAcrossChannelReleasesPathLocksThrottlesCleanupAndSharesAppend()
    {
        using var fixture = new Fixture();
        var log = fixture.CreateLog();

        // Derived With(...).Channel(...) preserves context without mutating base channel.
        log.Channel("single").WithContext("base", "yes");
        await log.With("order_id", "42").Channel("single").InfoAsync("order.paid", Token);
        await log.Channel("single").InfoAsync("order.other", Token);
        var singleLines = await File.ReadAllLinesAsync(Path.Combine(fixture.Root, "larasharp.log"), Token);
        Assert.Equal(2, singleLines.Length);
        var firstNode = JsonNode.Parse(singleLines[0])!.AsObject();
        var secondNode = JsonNode.Parse(singleLines[1])!.AsObject();
        Assert.Equal("42", firstNode["Context"]!["order_id"]!.GetValue<string>());
        Assert.Equal("yes", firstNode["Context"]!["base"]!.GetValue<string>());
        Assert.False(secondNode["Context"]!.AsObject().ContainsKey("order_id"));

        // Derived With(...).Stack(...) and Build(...) preserve context too.
        var recorder = new ChannelTests.Recorder();
        await log.With("trace_tag", "t1").Build(recorder, Severity.Debug).InfoAsync("derived.build", Token);
        Assert.Contains("\"trace_tag\":\"t1\"", Assert.Single(recorder.Entries).Json, StringComparison.Ordinal);
        await log.With("stack_tag", "s1").Stack("single", "null").InfoAsync("derived.stack", Token);
        Assert.Contains("\"stack_tag\":\"s1\"", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "larasharp.log"), Token), StringComparison.Ordinal);

        // Public Log constructor caches null/stream drivers across repeated writes.
        for (var i = 0; i < 4; i++)
            await log.Channel("null").InfoAsync("null.repeat", Token);

        // SinglePathLogDriver releases path locks after writes and throttles daily cleanup per day.
        var dailyDir = Path.Combine(fixture.Root, "throttled-daily");
        var daily = log.BuildDaily(dailyDir, retentionDays: 1, Severity.Debug);
        await daily.InfoAsync("first.write", Token);
        Assert.Equal(0, SinglePathLogDriver.ActiveLockCount);

        var stalePath = Path.Combine(dailyDir, "larasharp-2031-01-01.log");
        await File.WriteAllTextAsync(stalePath, "old\n", Token);
        await daily.InfoAsync("same.day.write", Token);
        Assert.True(File.Exists(stalePath));

        fixture.Clock.Freeze(fixture.Clock.Now().AddDays(1));
        await daily.InfoAsync("next.day.write", Token);
        Assert.False(File.Exists(stalePath));
        Assert.Equal(0, SinglePathLogDriver.ActiveLockCount);

        // LogFiles.AppendAsync opens with FileShare.ReadWrite | FileShare.Delete so concurrent readers never block.
        var activePath = Path.Combine(fixture.Root, "larasharp-2031-02-03.log");
        await log.InfoAsync("initial.shared", Token);
        using var reader = new FileStream(activePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await log.InfoAsync("concurrent.shared", Token);
        Assert.Contains("concurrent.shared", await File.ReadAllTextAsync(activePath, Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StreamLogDriverSerializesConcurrentAsyncWrites()
    {
        using var writer = new NonReentrantWriter();
        using var driver = new StreamLogDriver(writer);
        var entry = new LogEntry(new DateTimeOffset(2031, 2, 2, 12, 0, 0, TimeSpan.Zero), Severity.Info, "concurrent", "{\"Event\":\"concurrent\"}");

        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => driver.WriteAsync(entry, Token)));
        Assert.Equal(16, writer.LineCount);
    }

    [Fact]
    public async Task PailFilterAndPailCommandFilterByLevelTextAndUser()
    {
        var empty = new PailFilter();
        Assert.True(empty.IsEmpty);
        Assert.True(empty.Matches("plain text"));
        Assert.True(new PailFilter(Filter: "hello").Matches("say HELLO world"));
        Assert.False(new PailFilter(Filter: "missing").Matches("say hello"));
        Assert.False(new PailFilter(Level: Severity.Error).Matches("not json"));
        Assert.False(new PailFilter(Level: Severity.Error).Matches("[1,2,3]"));
        Assert.False(new PailFilter(Level: Severity.Error).Matches("{\"Level\":\"Unknown\"}"));

        using var fixture = new Fixture();
        using var files = new LogFiles(fixture.Root, fixture.Clock, singleFile: true);
        var path = Path.Combine(fixture.Root, "larasharp.log");
        await File.WriteAllLinesAsync(path, [
            "{\"Level\":\"Info\",\"Event\":\"order.paid\",\"Actor\":\"alice\"}",
            "{\"Level\":\"Error\",\"Event\":\"order.failed\",\"Actor\":\"bob\"}",
            "{\"Level\":\"Critical\",\"Event\":\"order.failed\",\"Actor\":\"alice\"}",
        ], Token);

        var filter = new PailFilter(Severity.Error, "order", "alice");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var output = new CancelOnFirstLineWriter(cts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.PailAsync(output, filter, cts.Token));
        Assert.Contains("Critical", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("bob", output.ToString(), StringComparison.Ordinal);

        Assert.Contains("--level=", CommandSignatureAttribute.Of(typeof(PailCommand)).Signature, StringComparison.Ordinal);
        var filteredArgs = new Arguments();
        filteredArgs.Add("level", "warning");
        filteredArgs.Add("filter", "pay");
        filteredArgs.Add("user", "alice");
        Assert.Equal(new PailFilter(Severity.Warning, "pay", "alice"), PailCommand.ParseFilter(filteredArgs));
        Assert.Null(PailCommand.ParseFilter(new Arguments()));
        var badArgs = new Arguments();
        badArgs.Add("level", "invalid");
        Assert.Throws<ArgumentException>(() => PailCommand.ParseFilter(badArgs));
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class MemoryLogDriver : ILogDriver
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class CapturingListener : ILogListener
    {
        public ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class TestHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "TestApp";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed class NonReentrantWriter : TextWriter
    {
        private int active;
        public int LineCount { get; private set; }
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref active, 1) != 0)
                throw new InvalidOperationException("Concurrent write detected.");
            try
            {
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                LineCount++;
            }
            finally
            {
                Interlocked.Exchange(ref active, 0);
            }
        }
    }

    private sealed class CancelOnFirstLineWriter(CancellationTokenSource cts) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken).ConfigureAwait(false);
            await cts.CancelAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task SharedPathLocksCoordinateLogFilesAndSinglePathDriverAndTolerateCleanFailures()
    {
        using var fixture = new Fixture();
        using var files = new LogFiles(fixture.Root, fixture.Clock, singleFile: true);
        var path = Path.Combine(fixture.Root, "larasharp.log");
        var log = fixture.CreateLog();
        var single = log.BuildSingle(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? path.ToUpperInvariant() : path, Severity.Debug);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            i % 2 == 0
                ? files.AppendAsync(daily: false, fixture.Clock.Today(), 14, $"{{\"n\":{i}}}", Token)
                : single.InfoAsync($"single.{i}", Token)));

        var lines = await File.ReadAllLinesAsync(path, Token);
        Assert.Equal(12, lines.Length);
        Assert.Equal(0, SinglePathLogDriver.ActiveLockCount);

        var dailyDir = Path.Combine(fixture.Root, "clean-resilient");
        Directory.CreateDirectory(dailyDir);
        var stale = Path.Combine(dailyDir, "larasharp-2031-01-01.log");
        await File.WriteAllTextAsync(stale, "old\n", Token);
        LogFiles.CleanDirectory(dailyDir, new DateOnly(2031, 2, 1), 7);
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public async Task PailAsyncTruncatesOversizedLinesAndContinuesToNextLine()
    {
        using var fixture = new Fixture();
        using var files = new LogFiles(fixture.Root, fixture.Clock, singleFile: true);
        var path = Path.Combine(fixture.Root, "larasharp.log");
        var oversized = new string('x', LogFiles.MaxLineBytes + 2048);
        await File.WriteAllTextAsync(path, oversized + "\nafter-oversized\n", Token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var lines = new List<string>();
        using var output = new CancelAfterLinesWriter(cts, lines, expectedLines: 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.PailAsync(output, filter: null, cts.Token));

        Assert.Equal(2, lines.Count);
        Assert.Equal(LogFiles.MaxLineBytes, lines[0].Length);
        Assert.Equal("after-oversized", lines[1]);
    }

    private sealed class CancelAfterLinesWriter(CancellationTokenSource cts, List<string> lines, int expectedLines)
        : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            lines.Add(buffer.ToString());
            if (lines.Count >= expectedLines)
                await cts.CancelAsync().ConfigureAwait(false);
        }
    }
}
