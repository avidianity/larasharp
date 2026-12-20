using Larasharp.Framework.Mail.Transports;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mail;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

public sealed class SmtpMailTransportTests
{
    private const string Sender = "sender@example.test";
    private static Email Message => new("buyer@example.test", "Invoice", "Payment received.");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlainServerRequiresExplicitOptIn(bool requireTls)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var options = new SmtpOptions(endpoint.Address.ToString(), endpoint.Port);
        if (!requireTls)
            options = options with { StartTls = false };
        var transport = new SmtpMailTransport(options, Sender);
        await Task.WhenAll(ReceiveAsync(listener, requireTls, timeout.Token), VerifyAsync(transport, requireTls, timeout.Token));
    }

    private static async Task VerifyAsync(SmtpMailTransport transport, bool requireTls, CancellationToken token)
    {
        if (requireTls)
            await Assert.ThrowsAsync<SmtpException>(() => transport.SendAsync(Message, token)).ConfigureAwait(false);
        else
            await transport.SendAsync(Message, token).ConfigureAwait(false);
    }

    [Fact]
    public async Task RefusesCredentialsBeforeConnectingOverPlaintext()
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, false, "buyer", new("example"));
        var transport = new SmtpMailTransport(options, Sender);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Message, TestContext.Current.CancellationToken));
    }

    private static async Task ReceiveAsync(TcpListener listener, bool requireTls, CancellationToken token)
    {
        using var connection = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 localhost").ConfigureAwait(false);
        Assert.StartsWith("EHLO ", await reader.ReadLineAsync(token).ConfigureAwait(false), StringComparison.Ordinal);
        await writer.WriteLineAsync("250 localhost").ConfigureAwait(false);
        if (requireTls)
        {
            try
            {
                var command = await reader.ReadLineAsync(token).ConfigureAwait(false);
                Assert.True(command is null or "QUIT");
            }
            catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
            {
                // A client refusing plaintext can reset the connection instead of sending QUIT.
            }
            return;
        }
        Assert.Equal($"MAIL FROM:<{Sender}>", await reader.ReadLineAsync(token).ConfigureAwait(false));
        await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
        Assert.Equal($"RCPT TO:<{Message.To}>", await reader.ReadLineAsync(token).ConfigureAwait(false));
        await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
        Assert.Equal("DATA", await reader.ReadLineAsync(token).ConfigureAwait(false));
        await writer.WriteLineAsync("354 Continue").ConfigureAwait(false);
        var lines = new List<string>();
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line && line != ".")
            lines.Add(line);
        Assert.Contains($"Subject: {Message.Subject}", lines);
        Assert.Contains(Message.Body, lines);
        await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
    }
}
