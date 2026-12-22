using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation;

/// <summary>Fluent configuration handle for a registered exception report callback.</summary>
public sealed class ReportableCallback
{
    private readonly Type exceptionType;
    private readonly Func<Exception, CancellationToken, Task<bool>> handler;
    private bool shouldStop;

    internal ReportableCallback(Type exceptionType, Func<Exception, CancellationToken, Task<bool>> handler)
    {
        this.exceptionType = exceptionType;
        this.handler = handler;
    }

    /// <summary>Gets a value indicating whether further reporting stops after this callback handles a matching exception.</summary>
    public bool StopsPropagation => shouldStop;

    /// <summary>Stops further report callbacks and default logging after this callback runs.</summary>
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches Laravel's reportable()->stop() fluent API.")]
    public ReportableCallback Stop()
    {
        shouldStop = true;
        return this;
    }

    internal bool Matches(Exception exception) => exceptionType.IsInstanceOfType(exception);

    internal async Task<bool> InvokeAsync(Exception exception, CancellationToken cancellationToken)
    {
        var keepGoing = await handler(exception, cancellationToken).ConfigureAwait(false);
        return shouldStop || !keepGoing;
    }
}
