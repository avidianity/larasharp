using Larasharp.Framework.Foundation.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Keeps what a package writes to the log.</summary>
internal sealed class CellLog(string category = "Larasharp.Framework.Tenancy.Cells") : IServiceProviderModule, ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> entries = new();

    internal IReadOnlyCollection<string> Entries => entries;

    public void Register(IServiceCollection services) => services.AddSingleton<ILoggerProvider>(this);

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith(category, StringComparison.Ordinal) ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        entries.Enqueue($"{logLevel} {formatter(state, exception)}");

    public void Dispose()
    {
    }
}
