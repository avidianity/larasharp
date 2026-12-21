using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Submits email to SendGrid v3 Mail Send. Configure the client with redirects disabled.</summary>
public sealed class SendGridMailTransport : MailTransport
{
    private static readonly Uri Endpoint = new("https://api.sendgrid.com/v3/mail/send");
    private readonly HttpClient client;
    private readonly Secret apiKey;
    private readonly string from;
    private readonly string? fromName;

    public SendGridMailTransport(HttpClient client, Secret apiKey, string from, string? fromName = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(apiKey);
        _ = MailValidator.ValidateAddress(from, nameof(from));
        if (fromName is not null)
            MailValidator.ValidateSingleLine(fromName, nameof(fromName));
        this.client = client;
        this.apiKey = apiKey;
        this.from = from;
        this.fromName = fromName;
    }

    private protected override async Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Reveal());
        request.Content = CreateContent(email);

        using var response = await SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw new HttpRequestException($"SendGrid returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
    }

    private ByteArrayContent CreateContent(Email email)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            WritePayload(writer, email);
        var content = new ByteArrayContent(buffer.WrittenMemory.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    private void WritePayload(Utf8JsonWriter writer, Email email)
    {
        writer.WriteStartObject();
        WritePersonalizations(writer, email);
        WriteEmailObject(writer, "from", email.From ?? from, email.FromName ?? fromName);
        if (email.ReplyTo is not null)
            WriteEmailObject(writer, "reply_to", email.ReplyTo);
        writer.WriteString("subject", email.Subject);
        WriteContentParts(writer, email);
        if (email.Attachments.Count > 0)
            WriteAttachments(writer, email.Attachments);
        if (email.Headers.Count > 0)
            WriteDictionary(writer, "headers", email.Headers);
        if (email.Tags.Count > 0)
            WriteCategories(writer, email.Tags);
        if (email.Metadata.Count > 0)
            WriteDictionary(writer, "custom_args", email.Metadata);
        writer.WriteEndObject();
    }

    private static void WritePersonalizations(Utf8JsonWriter writer, Email email)
    {
        writer.WriteStartArray("personalizations");
        writer.WriteStartObject();
        WriteRecipients(writer, "to", email.AllTo);
        if (email.Cc.Count > 0)
            WriteRecipients(writer, "cc", email.Cc);
        if (email.Bcc.Count > 0)
            WriteRecipients(writer, "bcc", email.Bcc);
        writer.WriteEndObject();
        writer.WriteEndArray();
    }

    private static void WriteRecipients(Utf8JsonWriter writer, string property, IReadOnlyList<string> addresses)
    {
        writer.WriteStartArray(property);
        foreach (var address in addresses)
        {
            writer.WriteStartObject();
            writer.WriteString("email", address);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteEmailObject(Utf8JsonWriter writer, string property, string address, string? displayName = null)
    {
        writer.WriteStartObject(property);
        writer.WriteString("email", address);
        if (displayName is not null)
            writer.WriteString("name", displayName);
        writer.WriteEndObject();
    }

    private static void WriteContentParts(Utf8JsonWriter writer, Email email)
    {
        writer.WriteStartArray("content");
        WriteContentItem(writer, "text/plain", email.Body);
        if (email.HtmlBody is not null)
            WriteContentItem(writer, "text/html", email.HtmlBody);
        writer.WriteEndArray();
    }

    private static void WriteContentItem(Utf8JsonWriter writer, string mediaType, string value)
    {
        writer.WriteStartObject();
        writer.WriteString("type", mediaType);
        writer.WriteString("value", value);
        writer.WriteEndObject();
    }

    private static void WriteAttachments(Utf8JsonWriter writer, IReadOnlyList<EmailAttachment> attachments)
    {
        writer.WriteStartArray("attachments");
        foreach (var attachment in attachments)
        {
            writer.WriteStartObject();
            writer.WriteString("content", attachment.Base64Content);
            writer.WriteString("type", attachment.ContentType);
            writer.WriteString("filename", attachment.FileName);
            if (attachment.ContentId is not null)
            {
                writer.WriteString("disposition", "inline");
                writer.WriteString("content_id", attachment.ContentId);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteCategories(Utf8JsonWriter writer, IReadOnlyList<string> tags)
    {
        writer.WriteStartArray("categories");
        foreach (var tag in tags)
            writer.WriteStringValue(tag);
        writer.WriteEndArray();
    }

    private static void WriteDictionary(Utf8JsonWriter writer, string property, IReadOnlyDictionary<string, string> values)
    {
        writer.WriteStartObject(property);
        foreach (var (name, value) in values)
            writer.WriteString(name, value);
        writer.WriteEndObject();
    }

    private async Task<HttpResponseMessage> SubmitAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new HttpRequestException("SendGrid request failed.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("SendGrid request timed out.");
        }
    }
}
