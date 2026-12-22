using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class JourneyState : IEventSubscriber, ILogListener, IExceptionReportSink
{
    internal static readonly Secret JwtSecret = new("0123456789abcdef0123456789abcdef");

    private int orderExecutions;
    private int recoveryExecutions;

    internal static async Task<AuthTokenResult> IssueJwtAsync(WebApplication app, string userId, CancellationToken cancellationToken)
    {
        using var scope = app.Services.CreateScope();
        var guard = (JwtAuthGuard)scope.ServiceProvider.GetRequiredService<IAuthManager>().Guard("jwt");
        return await guard.IssueAsync(new AuthUser(userId), null, cancellationToken).ConfigureAwait(false);
    }

    public int OrderExecutions => Volatile.Read(ref orderExecutions);
    public int RecoveryExecutions => Volatile.Read(ref recoveryExecutions);
    public ConcurrentQueue<JourneyOrderCreatedEvent> CreatedEvents { get; } = new();
    public ConcurrentQueue<FullStackOrderCommittedEvent> CommittedEvents { get; } = new();
    public ConcurrentQueue<LogEntry> Logs { get; } = new();
    public ConcurrentQueue<Exception> ReportedExceptions { get; } = new();

    public int IncrementOrders() => Interlocked.Increment(ref orderExecutions);
    public int IncrementRecoveries() => Interlocked.Increment(ref recoveryExecutions);

    public void Subscribe(EventDispatcher events)
    {
        events.Listen<JourneyOrderCreatedEvent>(item => CreatedEvents.Enqueue(item));
        events.Listen<FullStackOrderCommittedEvent>(item => CommittedEvents.Enqueue(item));
    }

    public ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default)
    {
        Logs.Enqueue(entry);
        return ValueTask.CompletedTask;
    }

    public Task ReportAsync(
        Exception exception,
        LogLevel level,
        IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken = default)
    {
        ReportedExceptions.Enqueue(exception);
        return Task.CompletedTask;
    }

    [SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Test fixture exception.")]
    internal sealed class ValidationDomainException(string message) : Exception(message);

    [SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Test fixture exception.")]
    internal sealed class UnauthorizedDomainException(string message) : Exception(message);

    [DontReport]
    [SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Test fixture exception.")]
    internal sealed class ForbiddenDomainException(string message) : Exception(message);
}
