using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Router;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Text;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Runs a router on a real port, as the program of an operator does. Without a database, the test gives it the routes.</summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The HTTP client owns its handler.")]
internal sealed class RouterApp : IAsyncDisposable
{
    private RouterApp(WebApplication web)
    {
        Web = web;
        Address = new Uri(web.Urls.Single());
        Http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = Address };
    }

    internal WebApplication Web { get; }

    internal Uri Address { get; }

    internal HttpClient Http { get; }

    internal RouteTable Table => Web.Services.GetRequiredService<RouteTable>();

    /// <summary>Reads the settings of a router with a few changes.</summary>
    internal static RouterSettings SettingsWith(params (string Name, string Value)[] changes)
    {
        // Nothing listens on this port, so the router of a test without a database never reads routes itself.
        (string Name, string Value)[] usual =
        [
            ("DB_CONNECTION", "pgsql"), ("DB_HOST", "127.0.0.1"), ("DB_PORT", "1"), ("DB_DATABASE", "central"),
            ("DB_USERNAME", "router"), ("DB_PASSWORD", "hidden"), ("DB_SSLMODE", "disable"), ("ROUTER_STOP_DELAY_SECONDS", "0"),
        ];
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in usual.Concat(changes))
            values[name] = value;
        return RouterSettings.From(values);
    }

    internal static Task<RouterApp> StartAsync(TimeProvider? time, params (string Name, string Value)[] settings) => StartWithAsync(
        builder =>
        {
            if (time is not null)
                builder.Services.AddSingleton(time);
        },
        settings);

    /// <summary>Starts a router in a program that also has settings of its own, such as the protocols of the server.</summary>
    internal static async Task<RouterApp> StartWithAsync(Action<WebApplicationBuilder> configure, params (string Name, string Value)[] settings)
    {
        var builder = WebApplication.CreateSlimBuilder(["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"]);
        configure(builder);
        CellsRouterTenancyServiceProvider.Register(builder.Services, SettingsWith(settings));
        var web = builder.Build();
        web.MapCellRouter();
        try
        {
            await web.StartAsync(TenancyWorkspace.Token).ConfigureAwait(false);
            return new RouterApp(web);
        }
        catch
        {
            await web.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Starts a router whose hostname <c>aa.example.com</c> belongs to a tenant of the cell with this address.</summary>
    internal static async Task<RouterApp> ServeAsync(Uri cell, params (string Name, string Value)[] settings)
    {
        var router = await StartAsync(null, settings).ConfigureAwait(false);
        router.Serve(cell);
        return router;
    }

    internal void Serve(Uri cell)
    {
        var (cellId, tenantId) = (Guid.NewGuid(), Guid.NewGuid());
        var map = RouteMap.From(
        [
            new RouteRow("revision", Guid.NewGuid(), null, string.Empty, false),
            new RouteRow("cell", cellId, null, cell.AbsoluteUri, true),
            new RouteRow("tenant", tenantId, cellId, "aa", false),
            new RouteRow("hostname", tenantId, null, "aa.example.com", false),
        ])!;
        Table.Replace(map);
        Table.Renew(Web.Services.GetRequiredService<TimeProvider>().GetTimestamp());
    }

    internal async Task<HttpResponseMessage> SendAsync(
        string method, string host, string path, HttpContent? body = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body,
            Version = Http.DefaultRequestVersion,
            VersionPolicy = Http.DefaultVersionPolicy,
        };
        request.Headers.Host = host;
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
        return await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TenancyWorkspace.Token).ConfigureAwait(false);
    }

    internal async Task<(int Status, string Body)> GetAsync(string host, string path, params (string Name, string Value)[] headers)
    {
        using var response = await SendAsync("GET", host, path, body: null, headers).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TenancyWorkspace.Token).ConfigureAwait(false));
    }

    /// <summary>Sends exactly these bytes, because an HTTP client changes some addresses, and returns the whole answer.</summary>
    internal async Task<string> SendRawAsync(string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", Address.Port, TenancyWorkspace.Token).ConfigureAwait(false);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request), TenancyWorkspace.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(TenancyWorkspace.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await Web.DisposeAsync().ConfigureAwait(false);
    }
}
