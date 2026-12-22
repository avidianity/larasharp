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
    public Task PlainServerRequiresExplicitOptIn(bool requireTls) => CheckServerAsync(requireTls, false);

    [Fact]
    public Task CredentialsAreNeverOfferedToPlainServers() => CheckServerAsync(true, true);

    private static async Task CheckServerAsync(bool requireTls, bool authenticate)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var options = new SmtpOptions(endpoint.Address.ToString(), endpoint.Port);
        if (authenticate)
            options = options with { Username = "buyer", Password = new("example") };
        if (!requireTls)
            options = options with { StartTls = false };
        var transport = new SmtpMailTransport(options, Sender);
        await Task.WhenAll(ReceiveAsync(listener, requireTls, timeout.Token), VerifyAsync(transport, requireTls, timeout.Token)).ConfigureAwait(true);
    }

    private static async Task VerifyAsync(SmtpMailTransport transport, bool requireTls, CancellationToken token)
    {
        if (requireTls)
            await Assert.ThrowsAsync<SmtpException>(() => transport.SendAsync(Message, token)).ConfigureAwait(false);
        else
            await transport.SendAsync(Message, token).ConfigureAwait(false);
    }

    [Fact]
    public Task RefusesCredentialsBeforeConnectingOverPlaintext() =>
        RejectCredentialsAsync(false, "buyer", "example");

    [Theory]
    [InlineData(true, null, "example")]
    [InlineData(true, "buyer", null)]
    [InlineData(true, "   ", "example")]
    [InlineData(true, "buyer", "   ")]
    public Task RefusesIncompleteCredentials(bool tls, string? user, string? password) =>
        RejectCredentialsAsync(tls, user, password);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConstructorRejectsImplicitTlsPort(bool startTls)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new SmtpMailTransport(new SmtpOptions("smtp.example.test", 465, startTls), Sender));
        Assert.Equal("options", error.ParamName);
        Assert.Contains("465", error.Message, StringComparison.Ordinal);
        Assert.Contains("STARTTLS", error.Message, StringComparison.Ordinal);
        Assert.Contains("587", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstructorsRejectNullDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new SmtpMailTransport(null!, Sender));
        Assert.Throws<ArgumentNullException>(() => new LogMailTransport(null!));
    }

    [Fact]
    public async Task LogMailTransportFallsBackToMicrosoftLoggerWithoutStructuredLog()
    {
        var messages = new List<string>();
        var collection = new ServiceCollection();
        collection.AddSingleton<ILogger<LogMailTransport>>(new RecordingLogger<LogMailTransport>(messages));
        await using var provider = collection.BuildServiceProvider();
        var transport = new LogMailTransport(provider.GetRequiredService<IServiceScopeFactory>());

        await transport.SendAsync(Message, TestContext.Current.CancellationToken);

        Assert.Equal(["mail.logged"], messages);

        await using var empty = new ServiceCollection().BuildServiceProvider();
        var unconfigured = new LogMailTransport(empty.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfigured.SendAsync(Message, TestContext.Current.CancellationToken));
    }

    private sealed class RecordingLogger<T>(List<string> messages) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Add(formatter(state, exception));
    }

    [Theory]
    [InlineData("Sender <sender@example.test>")]
    [InlineData("not-an-email")]
    [InlineData("   ")]
    public void ConstructorRejectsInvalidOrDisplayNameSender(string sender)
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, StartTls: false);
        Assert.Throws<ArgumentException>(() => new SmtpMailTransport(options, sender));
    }

    [Fact]
    public void ConstructorRejectsNullSender()
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, StartTls: false);
        Assert.Throws<ArgumentNullException>(() => new SmtpMailTransport(options, null!));
    }

    [Theory]
    [InlineData("Buyer <buyer@example.test>")]
    [InlineData("not-an-email")]
    [InlineData("   ")]
    public async Task SendRejectsInvalidOrDisplayNameRecipient(string recipient)
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, StartTls: false);
        var transport = new SmtpMailTransport(options, Sender);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            transport.SendAsync(new Email(recipient, "Invoice", "Body"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendRejectsNullRecipient()
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, StartTls: false);
        var transport = new SmtpMailTransport(options, Sender);
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            transport.SendAsync(new Email(null!, "Invoice", "Body"), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() =>
            transport.BuildMessage(new Email("buyer@example.test", "Invoice", "Body") { AdditionalTo = ["bad-address"] }));
    }

    [Fact]
    public void ConstructorRejectsNonPositiveTimeout()
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, StartTls: false);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmtpMailTransport(options, Sender, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmtpMailTransport(options, Sender, TimeSpan.FromMilliseconds(-1)));
    }

    [Fact]
    public Task ThrowsTimeoutExceptionWhenServerHangs() =>
        WithHangingServerAsync(TimeSpan.FromMilliseconds(150), transport =>
            Assert.ThrowsAsync<TimeoutException>(() => transport.SendAsync(Message, TestContext.Current.CancellationToken)));

    [Fact]
    public Task PropagatesCallerCancellationBeforeTimeout() =>
        WithHangingServerAsync(TimeSpan.FromSeconds(10), async transport =>
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            caller.CancelAfter(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                transport.SendAsync(Message, caller.Token)).ConfigureAwait(false);
        });

    private static async Task WithHangingServerAsync(TimeSpan timeout, Func<SmtpMailTransport, Task> assertAsync)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var stopServer = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var options = new SmtpOptions(endpoint.Address.ToString(), endpoint.Port, StartTls: false);
        var transport = new SmtpMailTransport(options, Sender, timeout);

        await Task.WhenAll(HoldConnectionAsync(listener, stopServer.Token), RunAndStopAsync()).ConfigureAwait(true);

        async Task RunAndStopAsync()
        {
            try
            {
                await assertAsync(transport).ConfigureAwait(false);
            }
            finally
            {
                await stopServer.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task HoldConnectionAsync(TcpListener listener, CancellationToken token)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when test finishes.
        }
    }

    private static async Task RejectCredentialsAsync(bool tls, string? user, string? password)
    {
        var options = new SmtpOptions(IPAddress.Loopback.ToString(), 25, tls, user, password is null ? null : new(password));
        var transport = new SmtpMailTransport(options, Sender);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Message, TestContext.Current.CancellationToken)).ConfigureAwait(true);
    }

    internal static async Task RunSmtpSessionAsync(
        TcpListener listener, Func<StreamReader, StreamWriter, Task> handle, CancellationToken token)
    {
        using var connection = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 localhost").ConfigureAwait(false);
        Assert.StartsWith("EHLO ", await reader.ReadLineAsync(token).ConfigureAwait(false), StringComparison.Ordinal);
        await writer.WriteLineAsync("250 localhost").ConfigureAwait(false);
        await handle(reader, writer).ConfigureAwait(false);
    }

    private static Task ReceiveAsync(TcpListener listener, bool requireTls, CancellationToken token) =>
        RunSmtpSessionAsync(listener, async (reader, writer) =>
        {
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
        }, token);
}
