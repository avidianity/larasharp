using Larasharp.Framework.Configuration;
using Microsoft.Extensions.Options;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Logging;

internal sealed class ExceptionLogSink(IServiceScopeFactory scopes, IOptions<HostOptions>? host = null) : IExceptionReportSink
{
    private const string EventName = "exception.reported";

    private readonly TimeSpan budget = host?.Value.ShutdownTimeout is { } timeout && timeout > TimeSpan.Zero && timeout < TimeSpan.FromSeconds(2)
        ? timeout / 2 : TimeSpan.FromSeconds(1);
    private Task? stalled;

    public async Task ReportAsync(Exception exception, LogLevel level, IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken = default)
    {
        if (level == LogLevel.None || Volatile.Read(ref stalled) is { IsCompleted: false })
            return;

        // A driver can block before returning a task or ignore cancellation. Its scope must outlive the wait.
        using var limit = new CancellationTokenSource(budget);
        var token = limit.Token;
        var write = Task.Run(() => WriteAsync(exception, level, context, token), CancellationToken.None);
        try
        {
            await write.WaitAsync(budget, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!write.IsCompleted)
        {
            Volatile.Write(ref stalled, write);
            _ = write.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task WriteAsync(Exception exception, LogLevel level, IReadOnlyDictionary<string, object?> context, CancellationToken cancellationToken)
    {
        var severity = level switch
        {
            LogLevel.Critical => Severity.Critical,
            LogLevel.Error => Severity.Error,
            LogLevel.Warning => Severity.Warning,
            LogLevel.Information => Severity.Info,
            _ => Severity.Debug,
        };
        var scope = scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, value) in context)
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
                fields[key] = value;
        fields["exception"] = exception.ToString();
        await log.WriteAsync(severity, EventName, exception, fields, cancellationToken).ConfigureAwait(false);
    }
}
