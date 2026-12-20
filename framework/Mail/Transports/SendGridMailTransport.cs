using Larasharp.Framework.Mail.Contracts;
using System.Net;
using System.Net.Http.Headers;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Submits plain text mail to SendGrid. Configure the client with redirects disabled.</summary>
public sealed class SendGridMailTransport(HttpClient client, Secret apiKey, string from) : IMailTransport
{
    private static readonly Uri Endpoint = new("https://api.sendgrid.com/v3/mail/send");

    public async Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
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
