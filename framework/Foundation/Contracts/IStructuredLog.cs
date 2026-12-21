namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Records structured framework events into the active log channel.</summary>
public interface IStructuredLog
{
    /// <summary>Writes an informational structured event.</summary>
    Task InfoAsync(string eventName, CancellationToken cancellationToken = default);
}
