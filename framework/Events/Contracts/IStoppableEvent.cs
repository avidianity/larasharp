namespace Larasharp.Framework.Events.Contracts;

/// <summary>An event that can halt propagation to subsequent listeners during dispatch.</summary>
public interface IStoppableEvent
{
    /// <summary>Gets a value indicating whether propagation to remaining listeners should stop.</summary>
    bool IsPropagationStopped { get; }
}
