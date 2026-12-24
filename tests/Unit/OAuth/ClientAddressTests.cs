using Larasharp.Framework.OAuth.Clients;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Unit.OAuth;

public sealed class ClientAddressTests
{
    [Theory]
    [InlineData("https://client.example.com/callback", true)]
    [InlineData("https://client.example.com:8443/callback?tenant=1", true)]
    [InlineData("http://127.0.0.1/callback", true)]
    [InlineData("http://[::1]:8080", true)]
    [InlineData("http://localhost:8080/callback", true)]
    [InlineData("com.example.app:/callback", true)]
    [InlineData("http://127.0.0.1:65535/callback", true)]
    [InlineData("http://127.0.0.1:65536/callback", false)]
    [InlineData("", false)]
    [InlineData("/callback", false)]
    [InlineData("http://client.example.com/callback", false)]
    [InlineData("http://127.0.0.1.evil.com/callback", false)]
    [InlineData("http://localhost@evil.com/callback", false)]
    [InlineData("http://127.0.0.2/callback", false)]
    [InlineData("https://user@client.example.com/callback", false)]
    [InlineData("https://client.example.com/callback#part", false)]
    [InlineData("https://client.example.com\\@evil.com", false)]
    [InlineData("https://client.example.com/a b", false)]
    [InlineData("https:client.example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("myapp:/callback", false)]
    public void RedirectUriRulesRejectAnythingAmbiguous(string address, bool allowed) =>
        Assert.Equal(allowed, RedirectUri.IsAllowed(address, allowPrivateScheme: true));

    [Theory]
    [InlineData("https://a.example.com/cb", "https://a.example.com/cb", true)]
    [InlineData("https://a.example.com/cb", "https://a.example.com:444/cb", false)]
    [InlineData("https://a.example.com/cb", "https://a.example.com/cb/", false)]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1:49152/cb", true)]
    [InlineData("http://127.0.0.1:3000/cb", "http://127.0.0.1/cb", true)]
    [InlineData("http://[::1]/cb", "http://[::1]:5000/cb", true)]
    [InlineData("http://localhost/cb", "http://localhost:5000/cb", true)]
    [InlineData("http://localhost/cb", "http://127.0.0.1:5000/cb", false)]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1:5000/other", false)]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1:5000/cb?x=1", false)]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1:5000@evil.com/cb", false)]
    [InlineData("http://127.0.0.1/cb", "https://127.0.0.1:5000/cb", false)]
    [InlineData("http://127.0.0.1/cb", "http://127.0.0.1:99999/cb", false)]
    public void OnlyTheLoopbackPortCanDiffer(string registered, string requested, bool matches) =>
        Assert.Equal(matches, RedirectUri.Matches(registered, requested));

    [Theory]
    [InlineData("https://client.example.com/client.json", true)]
    [InlineData("https://client.example.com/client?v=1", true)]
    [InlineData("https://client.example.com/", false)]
    [InlineData("https://client.example.com", false)]
    [InlineData("http://client.example.com/client", false)]
    [InlineData("https://client.example.com:8443/client", false)]
    [InlineData("https://client.example.com:443/client", false)]
    [InlineData("https://user:pass@client.example.com/client", false)]
    [InlineData("https://client.example.com/client#part", false)]
    [InlineData("https://client.example.com/a/../client", false)]
    [InlineData("https://client.example.com/./client", false)]
    [InlineData("https://CLIENT.example.com/client", false)]
    [InlineData("https://127.0.0.1/client", false)]
    [InlineData("https://2130706433/client", false)]
    [InlineData("https://0x7f.1/client", false)]
    [InlineData("https://[::1]/client", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("01k0000000000000000000000", false)]
    [InlineData(null, false)]
    public void ClientUrlMustBeCanonicalHttpsOnADnsName(string? value, bool valid) => Assert.Equal(valid, ClientMetadataUrl.IsValid(value));

    [Theory]
    [InlineData("8.8.8.8 172.32.0.1 2606:4700:4700::1111 ::ffff:8.8.8.8", true)]
    [InlineData("0.0.0.0 10.1.2.3 100.64.0.1 127.0.0.1 169.254.169.254 172.16.0.1 192.168.1.1 224.0.0.1 255.255.255.255", false)]
    [InlineData(":: ::1 ::ffff:127.0.0.1 ::ffff:169.254.169.254 ::127.0.0.1 64:ff9b::a9fe:a9fe 2002:7f00:1:: 2001:0:4136:e378:8000:63bf:3fff:fdd2 fc00::1 fe80::1 ff02::1", false)]
    public void OnlyPublicAddressesAreReachable(string addresses, bool isPublic)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        Assert.All(addresses.Split(' '), address => Assert.Equal(isPublic, PublicAddress.IsPublic(IPAddress.Parse(address))));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("8.8.8.8,169.254.169.254")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("")]
    public async Task ConnectionStopsWhenAHostResolvesToAPrivateAddress(string addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var resolved = addresses.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(IPAddress.Parse).ToArray();
        var connector = new PublicConnector((_, _) => Task.FromResult(resolved));
        using var http = new HttpClient(connector.CreateHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(
            new Uri($"http://rebind.example.com:{((IPEndPoint)listener.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken));

        Assert.Contains("public addresses only", error.ToString(), StringComparison.Ordinal);
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task ConnectionToAPublicAddressStopsWithItsRequest()
    {
        var connector = new PublicConnector((_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            connector.ConnectAsync(new DnsEndPoint("client.example.com", 443), canceled.Token));
    }

    [Fact]
    public void ConnectionsNeverFollowRedirectsOrProxies()
    {
        using var handler = new PublicConnector((_, _) => Task.FromResult(Array.Empty<IPAddress>())).CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }
}
