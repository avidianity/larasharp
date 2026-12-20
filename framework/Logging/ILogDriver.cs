namespace Larasharp.Framework.Logging;

public interface ILogDriver
{
    Task WriteAsync(LogEntry entry, CancellationToken cancellationToken);
}
