using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Submits plain text mail to SendGrid. Configure the client with redirects disabled.</summary>
public sealed class SendGridMailTransport : MailTransport
{
    private static readonly Uri Endpoint = new("https://api.sendgrid.com/v3/mail/send");
    private readonly HttpClient client;
    private readonly Secret apiKey;
    private readonly string from;

    public SendGridMailTransport(HttpClient client, Secret apiKey, string from)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        if (!MailAddress.TryCreate(from, out var parsed) || parsed.Address != from)
            throw new ArgumentException("Sender email address is invalid.", nameof(from));
        this.client = client;
        this.apiKey = apiKey;
        this.from = from;
    }

    private protected override async Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email.To);
        if (!MailAddress.TryCreate(email.To, out var recipient) || recipient.Address != email.To)
            throw new ArgumentException("Recipient email address is invalid.", nameof(email));

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Reveal());
        request.Content = JsonContent.Create(new
        {
            personalizations = new[] { new { to = new[] { new { email = email.To } } } },
            from = new { email = from },
            subject = email.Subject,
            content = new[] { new { type = "text/plain", value = email.Body } },
        });

        using var response = await SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Accepted)
        {
            throw new HttpRequestException($"SendGrid returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }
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
