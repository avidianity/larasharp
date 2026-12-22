using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Http;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Nested test-only exception types.")]
public sealed class ExceptionHandlingTests
{
    [Fact]
    public async Task ReportCallbacksHonorOrderingStopAndBooleanReturn()
    {
        var events = new List<string>();
        var sink = new RecordingSink();
        var config = new ExceptionConfiguration();
        var first = config.Report<InvalidOperationException>(ex => events.Add("sync:" + ex.Message));
        Assert.False(first.StopsPropagation);
        config.Report<InvalidOperationException>(async ex =>
        {
            await Task.Yield();
            events.Add("async:" + ex.Message);
        });
        config.Report<InvalidOperationException>(async (ex, _) =>
        {
            await Task.Yield();
            events.Add("async-ct:" + ex.Message);
        });
        config.Reportable<InvalidOperationException>(ex => events.Add("alias:" + ex.Message));
        config.Reportable<InvalidOperationException>(ex =>
        {
            events.Add("bool-true:" + ex.Message);
            return true;
        });
        config.Reportable<InvalidOperationException>(async (ex, _) =>
        {
            await Task.Yield();
            events.Add("async-bool:" + ex.Message);
            return ex.Message != "halt";
        });
        config.Report<ArgumentException>(ex => events.Add("stopped:" + ex.Message)).Stop();
        config.Report<ArgumentException>(_ => events.Add("never"));

        var handler = new ExceptionHandler(config, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;

        await handler.ReportAsync(new InvalidOperationException("go"), token);
        Assert.Equal(["sync:go", "async:go", "async-ct:go", "alias:go", "bool-true:go", "async-bool:go"], events);
        Assert.Single(sink.Records);

        events.Clear();
        sink.Records.Clear();
        await handler.ReportAsync(new InvalidOperationException("halt"), token);
        Assert.Equal(["sync:halt", "async:halt", "async-ct:halt", "alias:halt", "bool-true:halt", "async-bool:halt"], events);
        Assert.Empty(sink.Records);

        events.Clear();
        await handler.ReportAsync(new ArgumentException("bad"), token);
        Assert.Equal(["stopped:bad"], events);
        Assert.Empty(sink.Records);
    }

    [Fact]
    public async Task DontReportAttributeIgnoreAndStopIgnoringRespectHierarchy()
    {
        var sink = new RecordingSink();
        var config = new ExceptionConfiguration()
            .DontReport<BaseConfiguredException>()
            .Ignore<FormatException>()
            .StopIgnoring<DerivedConfiguredException>()
            .StopIgnoring<DerivedIgnoredException>();

        var handler = new ExceptionHandler(config, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;

        Assert.False(handler.ShouldReport(new IgnoredByAttributeException("attr")));
        Assert.False(handler.ShouldReport(new ChildOfAttributeIgnoredException("child")));
        Assert.True(handler.ShouldReport(new DerivedIgnoredException("unignored")));
        Assert.False(handler.ShouldReport(new BaseConfiguredException("base")));
        Assert.True(handler.ShouldReport(new DerivedConfiguredException("derived")));
        Assert.False(handler.ShouldReport(new FormatException("fmt")));

        await handler.ReportAsync(new IgnoredByAttributeException("attr"), token);
        await handler.ReportAsync(new BaseConfiguredException("base"), token);
        await handler.ReportAsync(new DerivedConfiguredException("derived"), token);
        await handler.ReportAsync(new DerivedIgnoredException("unignored"), token);

        Assert.Equal(["derived", "unignored"], sink.Records.Select(record => record.Exception.Message));

        var attrType = typeof(IgnoredByAttributeException);
        var reignored = new ExceptionConfiguration()
            .StopIgnoring(attrType)
            .DontReport(attrType);
        Assert.False(new ExceptionHandler(reignored).ShouldReport(new IgnoredByAttributeException("again")));
    }

    [Fact]
    public async Task DontReportDuplicatesDeduplicatesSameInstanceAcrossConcurrencyAndMapping()
    {
        var sink = new RecordingSink();
        var config = new ExceptionConfiguration()
            .DontReportDuplicates()
            .Map<SourceException, TargetException>(source => new TargetException("mapped:" + source.Message, source));

        var handler = new ExceptionHandler(config, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;
        var shared = new InvalidOperationException("once");
        var distinct = new InvalidOperationException("once");

        Assert.True(handler.ShouldReport(shared));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => handler.ReportAsync(shared, token)));
        Assert.False(handler.ShouldReport(shared));
        Assert.True(handler.ShouldReport(distinct));

        await handler.ReportAsync(distinct, token);
        Assert.Equal(2, sink.Records.Count);

        var mappedSource = new SourceException("src");
        await handler.ReportAsync(mappedSource, token);
        await handler.ReportAsync(mappedSource, token);
        Assert.Equal(3, sink.Records.Count);
        Assert.False(handler.ShouldReport(mappedSource));
    }

    [Fact]
    public async Task ThrottleSupportsLotteryAndWindowedRateLimitsWithKeysAndConcurrency()
    {
        var time = new ManualTime();
        var sink = new RecordingSink();
        var config = new ExceptionConfiguration()
            .Throttle(ex => ex switch
            {
                InvalidOperationException => ExceptionThrottle.Odds(1, 2),
                TimeoutException => ExceptionThrottle.PerMinute(2).By("timeout:" + ex.Message),
                FormatException => ExceptionThrottle.PerHour(1, "fmt"),
                IOException => ExceptionThrottle.PerWindow(3, TimeSpan.FromSeconds(10)),
                _ => null,
            });

        var handler = new ExceptionHandler(config, time: time, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;

        using (Lottery.ForceResultSequence([true, false, true]))
        {
            await handler.ReportAsync(new InvalidOperationException("1"), token);
            await handler.ReportAsync(new InvalidOperationException("2"), token);
            await handler.ReportAsync(new InvalidOperationException("3"), token);
        }
        Assert.Equal(["1", "3"], sink.Records.Select(record => record.Exception.Message));

        sink.Records.Clear();
        for (var i = 0; i < 4; i++)
            await handler.ReportAsync(new TimeoutException("a"), token);
        await handler.ReportAsync(new TimeoutException("b"), token);
        Assert.Equal(3, sink.Records.Count);

        time.Advance(TimeSpan.FromMinutes(1));
        await handler.ReportAsync(new TimeoutException("a"), token);
        Assert.Equal(4, sink.Records.Count);

        sink.Records.Clear();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => handler.ReportAsync(new IOException("burst"), token)));
        Assert.Equal(3, sink.Records.Count);

        sink.Records.Clear();
        await handler.ReportAsync(new FormatException("f1"), token);
        await handler.ReportAsync(new FormatException("f2"), token);
        Assert.Single(sink.Records);
        await handler.ReportAsync(new KeyNotFoundException("unthrottled"), token);
        Assert.Equal(2, sink.Records.Count);
    }

    [Fact]
    public async Task ThrottleEvictsExpiredBucketsAtCapacity()
    {
        var time = new ManualTime();
        var sink = new RecordingSink();
        var config = new ExceptionConfiguration()
            .Throttle(ex => ExceptionThrottle.PerWindow(1, TimeSpan.FromSeconds(5), ex.Message));
        var handler = new ExceptionHandler(config, time: time, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;

        for (var i = 0; i < 4096; i++)
            await handler.ReportAsync(new InvalidOperationException(i.ToString(CultureInfo.InvariantCulture)), token);

        // Even while all 4096 buckets are active (unexpired), evicting the oldest keeps throttling active.
        await handler.ReportAsync(new InvalidOperationException("overflow-key"), token);
        await handler.ReportAsync(new InvalidOperationException("overflow-key"), token);
        Assert.Equal(4097, sink.Records.Count);

        time.Advance(TimeSpan.FromSeconds(10));
        await handler.ReportAsync(new InvalidOperationException("after-expiry"), token);
        await handler.ReportAsync(new InvalidOperationException("after-expiry"), token);
        Assert.Equal(4098, sink.Records.Count);
    }

    [Fact]
    public async Task LevelsContextMappingReportableAndRenderableWorkTogether()
    {
        var sink = new RecordingSink();
        var derivedType = typeof(DerivedConfiguredException);
        var config = new ExceptionConfiguration()
            .Level<BaseConfiguredException>(LogLevel.Warning)
            .Level(derivedType, LogLevel.Critical)
            .Context(() => new Dictionary<string, object?> { ["env"] = "test", ["shared"] = "global" })
            .Context(() => throw new InvalidOperationException("bad context provider"))
            .Map<SourceException, TargetException>(ex => new TargetException("mapped:" + ex.Message, ex))
            .Map<NullMappedException, NullMappedException>(_ => null!)
            .Render<TargetException>((ex, ctx) => ctx is "custom" ? "rendered:" + ex.Message : null)
            .Renderable<FormatException>((ex, _) => "format:" + ex.Message)
            .ShouldRenderJsonWhen((ctx, _) => ctx is "json")
            .RespondUsing((response, ex, _) => $"{response}|{ex.Message}");

        var handler = new ExceptionHandler(config, sinks: [sink]);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(LogLevel.Error, handler.GetLogLevel(new InvalidOperationException()));
        Assert.Equal(LogLevel.Warning, handler.GetLogLevel(new BaseConfiguredException("w")));
        Assert.Equal(LogLevel.Critical, handler.GetLogLevel(new DerivedConfiguredException("c")));

        var contextEx = new ContextSourceException("src");
        var merged = handler.GetContext(contextEx);
        Assert.Equal("test", merged["env"]);
        Assert.Equal("exception", merged["shared"]);
        Assert.Equal(42, merged["order_id"]);

        await handler.ReportAsync(contextEx, new Dictionary<string, object?> { ["shared"] = "call", ["extra"] = true }, token);
        var reported = Assert.Single(sink.Records);
        Assert.Equal(typeof(TargetException), reported.Exception.GetType());
        Assert.Equal("call", reported.Context["shared"]);
        Assert.Equal(true, reported.Context["extra"]);
        Assert.Equal("target", reported.Context["mapped_key"]);

        var nullSource = new NullMappedException("stay");
        Assert.Same(nullSource, handler.Map(nullSource));

        Assert.Equal("rendered:mapped:src", handler.Render(contextEx, "custom"));
        Assert.Equal("self:fallback", handler.Render(new SelfRenderableException("fallback"), "other"));
        Assert.Equal("format:bad", handler.Render(new FormatException("bad"), "any"));
        Assert.Null(handler.Render(new InvalidOperationException("none"), "any"));

        Assert.True(handler.ShouldRenderJson("json", new InvalidOperationException()));
        Assert.False(handler.ShouldRenderJson("html", new InvalidOperationException()));
        Assert.Null(new ExceptionHandler(new ExceptionConfiguration()).ShouldRenderJson("json", new InvalidOperationException()));

        Assert.Equal("body|mapped:src", handler.CustomizeResponse("body", contextEx, "ctx"));
    }

    [Fact]
    public async Task ReportableExceptionAndFaultyCallbacksNeverCrashCaller()
    {
        var sink = new RecordingSink();
        var failingSink = new ThrowingSink();
        var logger = new RecordingLogger<ExceptionHandler>(LogLevel.Warning);
        var config = new ExceptionConfiguration();
        config.Report<InvalidOperationException>(_ => throw new InvalidOperationException("broken callback"));
        var handler = new ExceptionHandler(config, logger: logger, sinks: [failingSink, sink]);
        var token = TestContext.Current.CancellationToken;

        var handled = new SelfReportableException(stop: true);
        await handler.ReportAsync(handled, token);
        Assert.Equal(1, handled.Calls);
        Assert.Empty(sink.Records);

        var passThrough = new SelfReportableException(stop: false);
        await handler.ReportAsync(passThrough, token);
        Assert.Equal(1, passThrough.Calls);
        Assert.Single(sink.Records);

        var brokenReportable = new SelfReportableException(stop: false, fail: true);
        await handler.ReportAsync(brokenReportable, token);
        Assert.Equal(2, sink.Records.Count);

        await handler.ReportAsync(new InvalidOperationException("boom"), token);
        Assert.Equal(3, sink.Records.Count);
        Assert.NotEmpty(logger.Entries);

        var defaultLogger = new RecordingLogger<ExceptionHandler>(LogLevel.Warning);
        var fallbackConfig = new ExceptionConfiguration()
            .Level<InvalidOperationException>(LogLevel.Warning)
            .Level<FormatException>(LogLevel.Debug)
            .Context(() => new Dictionary<string, object?> { ["k"] = "v" });
        var fallbackHandler = new ExceptionHandler(fallbackConfig, logger: defaultLogger);
        await fallbackHandler.ReportAsync(new InvalidOperationException("logged"), token);
        await fallbackHandler.ReportAsync(new FormatException("suppressed-by-level"), token);
        var entry = Assert.Single(defaultLogger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.True(defaultLogger.ScopeEntered);

        var badContextHandler = new ExceptionHandler(new ExceptionConfiguration(), logger: defaultLogger);
        Assert.Empty(badContextHandler.GetContext(new FaultyContextException("oops")));
    }

    [Fact]
    public async Task FoundationServiceProviderComposesConfiguratorsAndValidatesArguments()
    {
        var calls = new List<string>();
        var services = new ServiceCollection();
        new FoundationServiceProvider().Register(services);
        services.AddSingleton<Action<ExceptionConfiguration>>(ex => ex.Report<InvalidOperationException>(_ => calls.Add("first")));
        services.AddSingleton<Action<ExceptionConfiguration>>(ex => ex.Report<InvalidOperationException>(_ => calls.Add("second")).Stop());

        using var provider = services.BuildServiceProvider();
        var handler = provider.GetRequiredService<IApplicationExceptionHandler>();
        await handler.ReportAsync(new InvalidOperationException("di"), TestContext.Current.CancellationToken);
        Assert.Equal(["first", "second"], calls);

        var config = new ExceptionConfiguration();
        Assert.Throws<ArgumentException>(() => config.DontReport(typeof(string)));
        Assert.Throws<ArgumentException>(() => config.StopIgnoring(typeof(int)));
        Assert.Throws<ArgumentException>(() => config.Level(typeof(object), LogLevel.Warning));
        Assert.Throws<ArgumentNullException>(() => ExceptionThrottle.FromLottery(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExceptionThrottle.PerWindow(0, TimeSpan.FromSeconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExceptionThrottle.PerWindow(1, TimeSpan.Zero));
        Assert.Throws<ArgumentException>(() => ExceptionThrottle.PerMinute(1).By(" "));
        Assert.Throws<ArgumentNullException>(() => new ExceptionHandler(null!));
    }

    [DontReport]
    private class IgnoredByAttributeException(string message) : Exception(message);

    private sealed class ChildOfAttributeIgnoredException(string message) : IgnoredByAttributeException(message);

    private sealed class DerivedIgnoredException(string message) : IgnoredByAttributeException(message);

    private class BaseConfiguredException(string message) : Exception(message);

    private sealed class DerivedConfiguredException(string message) : BaseConfiguredException(message);

    private class SourceException(string message) : Exception(message);

    private sealed class ContextSourceException(string message) : SourceException(message), IHasExceptionContext
    {
        public IReadOnlyDictionary<string, object?> Context() => new Dictionary<string, object?>
        {
            ["shared"] = "exception",
            ["order_id"] = 42,
        };
    }

    private sealed class TargetException(string message, Exception inner) : Exception(message, inner), IHasExceptionContext
    {
        public IReadOnlyDictionary<string, object?> Context() => new Dictionary<string, object?>
        {
            ["mapped_key"] = "target",
        };
    }

    private sealed class NullMappedException(string message) : Exception(message);

    private sealed class FaultyContextException(string message) : Exception(message), IHasExceptionContext
    {
        public IReadOnlyDictionary<string, object?> Context() => throw new InvalidOperationException("context failed");
    }

    private sealed class SelfReportableException(bool stop, bool fail = false) : Exception("self"), IReportableException
    {
        public int Calls { get; private set; }

        public Task<bool> ReportAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (fail)
                throw new InvalidOperationException("reportable failed");
            return Task.FromResult(stop);
        }
    }

    private sealed class SelfRenderableException(string message) : Exception(message), IRenderableException
    {
        public object? Render(object context) => "self:" + Message;
    }

    private sealed record ReportedRecord(Exception Exception, LogLevel Level, IReadOnlyDictionary<string, object?> Context);

    private sealed class RecordingSink : IExceptionReportSink
    {
        public ConcurrentQueue<ReportedRecord> Records { get; } = new();

        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            Records.Enqueue(new ReportedRecord(exception, level, context));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingSink : IExceptionReportSink
    {
        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("sink failed");
    }

    private sealed class RecordingLogger<T>(LogLevel minimum) : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public bool ScopeEntered { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            ScopeEntered = true;
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
