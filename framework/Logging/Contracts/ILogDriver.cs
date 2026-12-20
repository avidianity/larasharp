namespace Larasharp.Framework.Logging.Contracts;

public interface ILogDriver
{
    Task WriteAsync(LogEntry entry, CancellationToken cancellationToken);
}
