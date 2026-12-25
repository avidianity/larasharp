using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Http;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Serves the application of a <see cref="TenancyWorkspace"/> on a real port, and sends requests to any hostname.</summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The HTTP client owns its handler.")]
internal sealed class TenancyWebApp : IAsyncDisposable
{
    internal const string UserHeader = "X-Test-User";
    private readonly HttpClient http;
    private TenancyWorkspace? owned;

    private TenancyWebApp(WebApplication web)
    {
        Web = web;
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(web.Urls.Single()) };
    }

    internal WebApplication Web { get; }

    internal TenancyWorkspace Workspace => owned!;

    /// <summary>Starts an application with the given tenants, and removes its files with it.</summary>
    internal static Task<TenancyWebApp> StartWithTenantsAsync(params string[] codes) =>
        StartWithTenantsAsync(environment: null, modules: [], codes);

    internal static async Task<TenancyWebApp> StartWithTenantsAsync(
        string? environment, IServiceProviderModule[] modules, params string[] codes)
    {
        var workspace = await TenancyWorkspace.CreateAsync(environment: environment).ConfigureAwait(false);
        await workspace.CreateTenantsAsync(codes).ConfigureAwait(false);
        var app = await StartAsync(workspace, modules: modules).ConfigureAwait(false);
        app.owned = workspace;
        return app;
    }

    internal static async Task<TenancyWebApp> StartAsync(
        TenancyWorkspace workspace,
        Action<IServiceCollection>? services = null,
        Action<IApplicationBuilder>? middleware = null,
        Action<WebApplication>? routes = null,
        Action<IBroadcastChannelRegistry>? channels = null,
        Type[]? controllers = null,
        params IServiceProviderModule[] modules)
    {
        var definition = workspace.Define(modules)
            .WithRouting(
                api: web =>
                {
                    web.MapControllers();
                    routes?.Invoke(web);
                },
                channels: channels)
            .WithMiddleware(middleware ?? (pipeline =>
            {
                if (channels is not null)
                    pipeline.UseWebSockets();
                pipeline.UseTenancy();
                pipeline.UseCookies();
                if (channels is not null)
                    pipeline.UseBroadcastingSocketId();
            }));
        var web = definition.CreateWeb(
            ["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"],
            new ApplicationBuilderOptions
            {
                Services = collection =>
                {
                    collection.AddTransient(provider => new TenantItemsController(provider.GetRequiredService<ITenancy>(), provider));
                    TestRoutes.Controllers([typeof(TenantItemsController), .. controllers ?? []])(collection);
                    services?.Invoke(collection);
                },
                Middleware = SignInFromHeader,
            },
            workspace.Root);
        try
        {
            await web.StartAsync(TenancyWorkspace.Token).ConfigureAwait(false);
            return new TenancyWebApp(web);
        }
        catch
        {
            await web.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<(int Status, string Body, HttpResponseMessage Response)> SendAsync(
        string method, string host, string path, params (string Name, string Value)[] headers) =>
        await SendAsync(method, host, path, body: null, headers).ConfigureAwait(false);

    internal async Task<(int Status, string Body, HttpResponseMessage Response)> SendAsync(
        string method, string host, string path, HttpContent? body, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = body };
        request.Headers.Host = host;
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
        var response = await http.SendAsync(request, TenancyWorkspace.Token).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TenancyWorkspace.Token).ConfigureAwait(false), response);
    }

    internal async Task<string> GetAsync(string host, string path, params (string Name, string Value)[] headers)
    {
        var (status, body, response) = await SendAsync("GET", host, path, headers).ConfigureAwait(false);
        response.Dispose();
        return status == 200 ? body.Trim('"') : status.ToString(CultureInfo.InvariantCulture);
    }

    private static void SignInFromHeader(IApplicationBuilder pipeline) => pipeline.Use((context, next) =>
    {
        if (context.Request.Headers.TryGetValue(UserHeader, out var user))
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"));
        return next(context);
    });

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await Web.DisposeAsync().ConfigureAwait(false);
        if (owned is not null)
            await owned.DisposeAsync().ConfigureAwait(false);
    }
}
