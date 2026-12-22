namespace Larasharp.Framework.Events.Contracts;

/// <summary>Intercepts dispatched events after listeners execute, decoupling optional subsystems.</summary>
public interface IEventDispatchInterceptor
{
    /// <summary>Invoked when an event is dispatched.</summary>
    /// <param name="value">The dispatched event instance.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when interception finishes.</returns>
    Task OnDispatchedAsync(object value, CancellationToken cancellationToken = default);
}
