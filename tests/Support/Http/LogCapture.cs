using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Http;

/// <summary>Captures error log entries written by the host.</summary>
internal sealed class LogCapture(LogLevel minimum = LogLevel.Error) : ILoggerProvider
{
    private readonly ConcurrentQueue<string> errors = new();

    public IEnumerable<string> Errors => errors;

    public ILogger CreateLogger(string categoryName) => new Logger(errors, minimum);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<string> errors, LogLevel minimum) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                errors.Enqueue(formatter(state, exception));
            }
        }
    }
}
