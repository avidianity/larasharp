using System.Collections.Concurrent;

namespace Larasharp.Tests.Feature.Mcp;

/// <summary>Captures every log entry at every level, with its exception.</summary>
internal sealed class McpLogs : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> entries = new();

    public string Text => string.Join('\n', entries);

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        entries.Enqueue(formatter(state, exception) + exception);

    public void Dispose()
    {
    }
}
