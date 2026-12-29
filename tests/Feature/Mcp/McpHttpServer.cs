using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Http;
using Larasharp.Tests.McpHost;
using Larasharp.Tests.Support.Core;
using ModelContextProtocol.Client;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

/// <summary>Runs the MCP test application on a loopback port.</summary>
[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns them.")]
internal sealed class McpHttpServer : IAsyncDisposable
{
    public const string PublicUrl = "https://orders.example.com";
    public const string PartnerToken = "sub=ada&aud=https://orders.example.com/mcp/partners&scope=orders:read";

    private readonly TempWorkspace workspace;
    private readonly WebApplication app;

    private McpHttpServer(TempWorkspace workspace, WebApplication app, McpLogs logs)
    {
        this.workspace = workspace;
        this.app = app;
        Logs = logs;
        Http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public McpLogs Logs { get; }

    public async Task<string> ReadLogAsync()
    {
        var path = workspace.PathOf("storage", "logs", "larasharp.log");
        // The server can still append to the log while the test reads it on Windows.
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Token);
    }

    public HttpClient Http { get; }

    public CallJournal Journal => app.Services.GetRequiredService<CallJournal>();

    public static async Task<McpHttpServer> StartAsync(Action<HttpOptions>? configure = null)
    {
        var workspace = Workspace();
        var logs = new McpLogs();
        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                services.AddLogging(logging => logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
                if (configure is not null)
                    services.PostConfigure(configure);
            },
        };
        var app = McpHostApplication.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], setup, workspace.Root);
        await app.StartAsync(Token);
        return new McpHttpServer(workspace, app, logs);
    }

    public static TempWorkspace Workspace()
    {
        var workspace = new TempWorkspace("larasharp-mcp-");
        File.Copy(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), workspace.PathOf(".env.example"));
        EnvironmentFile.Initialize(workspace.Root);
        File.AppendAllText(workspace.PathOf(".env"), $"\nAPP_URL={PublicUrl}\nLOG_CHANNEL=single\n");
        return workspace;
    }

    public async Task<McpClient> ConnectAsync(string server, string? token = null, string? version = null)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(Http.BaseAddress!, "/mcp/" + server),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = token is null ? null : new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
        });
        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = version }, cancellationToken: Token);
    }

    public async Task<HttpResponseMessage> PostAsync(string server, string message, string? token = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp/" + server, UriKind.Relative))
        {
            Content = new StringContent(message, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        return await Http.SendAsync(request, Token);
    }

    /// <summary>One request in the 2025-06-18 format, which needs no handshake in stateless mode.</summary>
    public static string Message(string method, string parameters = "{}") =>
        $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""";

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await app.DisposeAsync();
        workspace.Dispose();
    }
}
