namespace Larasharp.Framework.Logging.Contracts;

/// <summary>Observes structured <see cref="LogEntry"/> records after delivery.</summary>
public interface ILogListener
{
    ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default);
}
