using Xunit;

namespace Larasharp.Tests.Support.Core;

/// <summary>Writes the errors that an application logs to the output of the running test, because a caught exception is visible nowhere else when the test fails.</summary>
internal sealed class ErrorOutput : ILoggerProvider, ILogger
{
    internal static ErrorOutput Instance { get; } = new();

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Error or LogLevel.Critical;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel) || TestContext.Current.TestOutputHelper is not { } output)
            return;
        try
        {
            output.WriteLine($"{logLevel}: {formatter(state, exception)}\n{exception}".TrimEnd());
        }
        catch (InvalidOperationException)
        {
            // The test ended while its application still worked.
        }
    }

    public void Dispose()
    {
        // Every application of the tests uses this instance.
    }
}
