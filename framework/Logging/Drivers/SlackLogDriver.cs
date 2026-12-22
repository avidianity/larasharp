using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Support;
using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Logging.Drivers;

internal sealed class SlackLogDriver(HttpClient client, Secret webhook) : ILogDriver
{
    private readonly Uri endpoint = new(webhook.Reveal());

    public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        using var payload = new StringContent(FormatPayload(entry), Encoding.UTF8, "application/json");
        // The webhook path is the credential, so keep it out of the System.Net.Http span's url.full tag.
        using var suppression = TelemetrySuppression.Begin();
        try
        {
            using var response = await client.PostAsync(endpoint, payload, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK ||
                (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim() != "ok")
                throw new InvalidOperationException($"Slack rejected the log event (HTTP {(int)response.StatusCode}).");
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Slack delivery failed.");
        }
    }

    private static string FormatPayload(LogEntry entry)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("text", $"[{entry.Level}] {entry.EventName}");
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
