using Larasharp.Framework.Mail.Transports;
using System.Net;
using System.Text.Json.Nodes;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

public sealed class SendGridMailTransportTests
{
    private static readonly Email Message = new("buyer@example.test", "Invoice", "Total\n€42");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PostsPlainTextToGlobalEndpointWithRequestScopedCredentials()
    {
        using var handler = new Handler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://api.sendgrid.com/v3/mail/send"), request.RequestUri);
            Assert.Equal("Bearer test-key", request.Headers.Authorization?.ToString());
            Assert.Equal("application/json", request.Content?.Headers.ContentType?.MediaType);
            var body = await request.Content!.ReadAsStringAsync(token).ConfigureAwait(true);
            var expected = JsonNode.Parse("""
                {
                  "personalizations": [{"to": [{"email": "buyer@example.test"}]}],
                  "from": {"email": "sales@example.test"},
                  "subject": "Invoice",
                  "content": [{"type": "text/plain", "value": "Total\n€42"}]
                }
                """);
            Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(body)));
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });
        using var client = new HttpClient(handler);

        await Transport(client).SendAsync(Message, Token);

        Assert.Null(client.DefaultRequestHeaders.Authorization);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ReportsOnlyStatusWithoutRetry(HttpStatusCode status)
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            ReasonPhrase = "sensitive",
            Content = new StringContent("sensitive"),
        }));
        using var client = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Transport(client).SendAsync(Message, Token));

        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("sensitive", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RedactsNetworkErrors()
    {
        var error = await SendFailureAsync<HttpRequestException>(new HttpRequestException("test-key"));
        Assert.DoesNotContain("test-key", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PropagatesCallerCancellation()
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var handler = new Handler(async (_, token) =>
        {
            await source.CancelAsync().ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Transport(client).SendAsync(Message, source.Token));
    }

    [Fact]
    public async Task MapsHttpClientTimeoutToTimeoutException()
    {
        var error = await SendFailureAsync<TimeoutException>(new TaskCanceledException("Simulated client timeout."));
        Assert.Equal("SendGrid request timed out.", error.Message);
    }

    [Fact]
    public async Task ValidatesConstructorArgumentsAndRecipientBeforeSending()
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
        using var client = new HttpClient(handler);
        var key = new Secret("test-key");

        Assert.Throws<ArgumentNullException>(() => new SendGridMailTransport(null!, key, "sales@example.test"));
        Assert.Throws<ArgumentNullException>(() => new SendGridMailTransport(client, null!, "sales@example.test"));
        Assert.Throws<ArgumentNullException>(() => new SendGridMailTransport(client, key, null!));
        Assert.Throws<ArgumentException>(() => new SendGridMailTransport(client, key, "   "));
        Assert.Throws<ArgumentException>(() => new SendGridMailTransport(client, key, "not-an-email"));
        Assert.Throws<ArgumentException>(() => new SendGridMailTransport(client, key, "Sales <sales@example.test>"));

        var transport = Transport(client);
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(new Email(null!, "Subject", "Body"), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("   ", "Subject", "Body"), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("not-an-email", "Subject", "Body"), Token));
        Assert.Equal(0, handler.Calls);
    }

    private static async Task<TException> SendFailureAsync<TException>(Exception thrown)
        where TException : Exception
    {
        using var handler = new Handler((_, _) => throw thrown);
        using var client = new HttpClient(handler);
        return await Assert.ThrowsAsync<TException>(() => Transport(client).SendAsync(Message, Token)).ConfigureAwait(false);
    }

    private static SendGridMailTransport Transport(HttpClient client) =>
        new(client, new Secret("test-key"), "sales@example.test");

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request, cancellationToken);
        }
    }
}
