using System.Text;
using System.Text.RegularExpressions;
using Larasharp.Framework.Configuration;
using Microsoft.Extensions.Options;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Logging;

internal sealed partial class ExceptionLogSink : IExceptionReportSink, IDisposable
{
    private const string EventName = "exception.reported";
    private static readonly TimeSpan DeliveryLimit = TimeSpan.FromSeconds(5);
    private readonly IServiceScopeFactory scopes;
    private readonly CancellationTokenSource shutdown = new();
    private readonly CancellationTokenRegistration stopping;
    private long nextWarning;
    private int disposed;
    private Task? stalled;

    public ExceptionLogSink(IServiceScopeFactory scopes, IOptions<HostOptions>? host = null, IHostApplicationLifetime? lifetime = null)
    {
        this.scopes = scopes;
        if (lifetime is not null && host?.Value.ShutdownTimeout is { } timeout && timeout >= TimeSpan.Zero)
        {
            stopping = lifetime.ApplicationStopping.Register(() =>
            {
                if (Volatile.Read(ref disposed) != 0)
                    return;
                try
                {
                    shutdown.CancelAfter(timeout / 2);
                }
                catch (ObjectDisposedException)
                {
                    // Sink disposed while stopping callback was in flight.
                }
            });
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        stopping.Dispose();
        shutdown.Dispose();
    }

    public async Task ReportAsync(Exception exception, LogLevel level, IReadOnlyDictionary<string, object?> context,
        CancellationToken cancellationToken = default)
    {
        if (level == LogLevel.None)
            return;
        if (Volatile.Read(ref disposed) != 0 || shutdown.IsCancellationRequested || Volatile.Read(ref stalled) is { IsCompleted: false })
        {
            Warn();
            return;
        }

        // Keep the wait independent of synchronous driver code, including cancellation callbacks.
        using var limit = TryCreateLimit(cancellationToken);
        if (limit is null)
        {
            Warn();
            return;
        }
        limit.CancelAfter(DeliveryLimit);
        CancellationTokenSource? driver = new();
        try
        {
            var token = driver.Token;
            var write = Task.Run(() => WriteAsync(exception, level, context, token), CancellationToken.None);
            try
            {
                await write.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                Volatile.Write(ref stalled, write);
                Warn();
                var stalledDriver = driver;
                driver = null;
                ScheduleStalledCleanup(stalledDriver, write);
            }
            catch (Exception error) when (error is not OutOfMemoryException && !TakeWarning())
            {
                // The handler logs the first failure of a minute. A destination that stays broken must not flood the console.
            }
        }
        finally
        {
            driver?.Dispose();
        }
    }

    private CancellationTokenSource? TryCreateLimit(CancellationToken cancellationToken)
    {
        try
        {
            return CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static void ScheduleStalledCleanup(CancellationTokenSource driver, Task write) =>
        _ = CleanupStalledAsync(driver, write);

    private static async Task CleanupStalledAsync(CancellationTokenSource driver, Task write)
    {
        try
        {
            var cancel = driver.CancelAsync();
            await Task.WhenAll(cancel, write).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Observe faults from cancellation callbacks or the stalled write before releasing the token source.
        }
        finally
        {
            driver.Dispose();
        }
    }

    private void Warn()
    {
        if (TakeWarning())
            System.Console.Error.WriteLine("Exception report was not delivered.");
    }

    private bool TakeWarning()
    {
        var now = Environment.TickCount64;
        var next = Volatile.Read(ref nextWarning);
        return now >= next && Interlocked.CompareExchange(ref nextWarning, now + 60000, next) == next;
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
        fields["exception"] = FormatException(exception);
        await log.WriteAsync(severity, EventName, exception, fields, cancellationToken).ConfigureAwait(false);
    }

    private static string FormatException(Exception exception)
    {
        var text = RedactPemBlocks(exception.ToString());
        text = AuthHeaderSecretPattern().Replace(text, "$1 [REDACTED]");
        text = UrlCredentialPattern().Replace(text, "$1:[REDACTED]@");
        return KeyValueSecretPattern().Replace(text, "$1$2[REDACTED]");
    }

    private static string RedactPemBlocks(string text)
    {
        var start = text.IndexOf("-----BEGIN ", StringComparison.Ordinal);
        if (start < 0)
            return text;

        var builder = new StringBuilder(text.Length);
        var cursor = 0;
        while (start >= 0 && TryFindPemEnd(text, start, out var end))
        {
            builder.Append(text, cursor, start - cursor).Append("[REDACTED]");
            cursor = end;
            start = text.IndexOf("-----BEGIN ", cursor, StringComparison.Ordinal);
        }

        return cursor == 0 ? text : builder.Append(text, cursor, text.Length - cursor).ToString();
    }

    private static bool TryFindPemEnd(string text, int start, out int end)
    {
        var headerEnd = text.IndexOf("-----", start + 11, StringComparison.Ordinal);
        var footerStart = headerEnd >= 0 ? text.IndexOf("-----END ", headerEnd + 5, StringComparison.Ordinal) : -1;
        var footerEnd = footerStart >= 0 ? text.IndexOf("-----", footerStart + 9, StringComparison.Ordinal) : -1;
        end = footerEnd + 5;
        return footerEnd >= 0;
    }

    [GeneratedRegex(@"\b(Bearer|Basic)\s+[^\s""',;]+", RegexOptions.IgnoreCase)]
    private static partial Regex AuthHeaderSecretPattern();

    [GeneratedRegex(@"(?<=://)([^/\s:@]+):([^/\s@]+)@")]
    private static partial Regex UrlCredentialPattern();

    [GeneratedRegex(@"\b(password|pwd|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|token|accountkey|sharedaccesskey|private[_-]?key)((?:\\?[""'])?\s*[=:]\s*)(?:\\""(?:\\(?:\\(?:\\""|\\\\|[^""\\\r\n])|[^""\\\r\n])|[^""\\\r\n])+(?:\\"")?|""(?:\\.|[^""\\\r\n])+""?|'(?:\\.|[^'\\\r\n])+'?|[^\s;&,""'\]}]+)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecretPattern();
}
