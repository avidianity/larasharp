using System.Collections.Concurrent;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Captures every warning of a test application.</summary>
internal sealed class WarningCapture : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> messages = new();

    public IEnumerable<string> Messages => messages;

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
            messages.Enqueue(formatter(state, exception));
    }

    public void Dispose()
    {
    }
}
