using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Foundation.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastDriversTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NullAndArrayDriversDeliverAuthorizeAndClear()
    {
        var nullDriver = new NullBroadcastDriver();
        Assert.Equal("null", nullDriver.Name);
        await nullDriver.BroadcastAsync(BroadcastMessage.Prepare(["news"], "NewsPosted", new Dictionary<string, object?> { ["id"] = 1 }), Token);
        var nullAuth = await nullDriver.AuthorizeAsync("private-news", "123.456", null, Token);
        Assert.True(nullAuth.Authorized);

        var arrayDriver = new ArrayBroadcastDriver();
        Assert.Equal("array", arrayDriver.Name);
        await arrayDriver.BroadcastAsync(BroadcastMessage.Prepare(["orders.1", "orders.2"], "OrderUpdated", new Dictionary<string, object?> { ["status"] = "paid" }, socketId: "10.20"), Token);

        var record = Assert.Single(arrayDriver.Sent);
        Assert.Equal(["orders.1", "orders.2"], record.Channels);
        Assert.Equal("OrderUpdated", record.EventName);
        Assert.Equal("paid", record.PlainPayload["status"]);
        Assert.Equal("10.20", record.SocketId);
        Assert.Equal("array", record.Connection);

        var arrayAuth = await arrayDriver.AuthorizeAsync("presence-orders.1", "10.20", new { user_id = "7" }, Token);
        Assert.True(arrayAuth.Authorized);
        Assert.Equal("array:10.20:presence-orders.1", arrayAuth.Auth);
        Assert.Contains("user_id", arrayAuth.ChannelData, StringComparison.Ordinal);

        arrayDriver.Clear();
        Assert.Empty(arrayDriver.Sent);
    }

    [Fact]
    public async Task LogBroadcastDriverSupportsDirectLoggerStructuredLogAndScopedLogger()
    {
        var directLogger = new BroadcastLogSpy();
        var direct = new LogBroadcastDriver(directLogger);
        Assert.Equal("log", direct.Name);
        await direct.BroadcastAsync(BroadcastMessage.Prepare(["alerts"], "AlertRaised", new Dictionary<string, object?>(), socketId: "5.6"), Token);
        Assert.Contains(directLogger.Messages, line => line.Contains("AlertRaised", StringComparison.Ordinal) && line.Contains("alerts", StringComparison.Ordinal));
        Assert.True((await direct.AuthorizeAsync("private-alerts", "5.6", null, Token)).Authorized);

        var structuredEntries = new List<string>();
        await using var structuredProvider = new ServiceCollection()
            .AddSingleton<IStructuredLog>(new RecordingStructuredLog(structuredEntries))
            .BuildServiceProvider();
        var structuredDriver = new LogBroadcastDriver(structuredProvider.GetRequiredService<IServiceScopeFactory>());
        await structuredDriver.BroadcastAsync(BroadcastMessage.Prepare(["chat"], "MessageSent", new Dictionary<string, object?>()), Token);
        Assert.Single(structuredEntries, entry => entry.Contains("MessageSent", StringComparison.Ordinal));

        var scopedLogger = new BroadcastLogSpy();
        await using var scopedProvider = new ServiceCollection()
            .AddSingleton<ILogger<LogBroadcastDriver>>(scopedLogger)
            .BuildServiceProvider();
        var scopedDriver = new LogBroadcastDriver(scopedProvider.GetRequiredService<IServiceScopeFactory>());
        await scopedDriver.BroadcastAsync(BroadcastMessage.Prepare(["feed"], "FeedUpdated", new Dictionary<string, object?>()), Token);
        Assert.Single(scopedLogger.Messages, line => line.Contains("FeedUpdated", StringComparison.Ordinal));

        await using var emptyProvider = new ServiceCollection().BuildServiceProvider();
        var unconfigured = new LogBroadcastDriver(emptyProvider.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfigured.BroadcastAsync(BroadcastMessage.Prepare(["feed"], "FeedUpdated", new Dictionary<string, object?>()), Token));
    }

    private sealed class BroadcastLogSpy : ILogger<LogBroadcastDriver>
    {
        public List<string> Messages { get; } = [];
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Information)
                return;
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class RecordingStructuredLog(List<string> lines) : IStructuredLog
    {
        public Task DebugAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task InfoAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task WarningAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task ErrorAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);

        private Task Append(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lines.Add(message);
            return Task.CompletedTask;
        }
    }
}
