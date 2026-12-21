namespace Larasharp.Framework.Events.Contracts;

/// <summary>Registers listeners for multiple event types in a single class, like Laravel event subscribers.</summary>
public interface IEventSubscriber
{
    /// <summary>Registers event handlers on <paramref name="events"/>.</summary>
    /// <param name="events">The event dispatcher.</param>
    void Subscribe(EventDispatcher events);
}
