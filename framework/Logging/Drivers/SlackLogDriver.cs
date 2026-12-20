using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Support;
using System.Net;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class SlackLogDriver(HttpClient client, Secret webhook) : ILogDriver
{
    private readonly Uri endpoint = new(webhook.Reveal());

    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        var payload = new { text = $"[{entry.Level}] {entry.EventName}" };
        try
        {
            using var response = await client.PostAsJsonAsync(endpoint, payload, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK ||
                (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim() != "ok")
                throw new InvalidOperationException($"Slack rejected the log event (HTTP {(int)response.StatusCode}).");
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Slack delivery failed.");
        }
    }
}
