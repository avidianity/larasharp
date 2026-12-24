using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Security.Claims;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Serves the application of a <see cref="TenancyWorkspace"/> on a real port, and sends requests to any hostname.</summary>
internal sealed class TenancyWebApp : IAsyncDisposable
{
    internal const string UserHeader = "X-Test-User";
    private readonly HttpClient http;
    private TenancyWorkspace? owned;

    private TenancyWebApp(WebApplication web)
    {
        Web = web;
        http = new HttpClient { BaseAddress = new Uri(web.Urls.Single()) };
    }

    internal WebApplication Web { get; }

    internal TenancyWorkspace Workspace => owned!;

    /// <summary>Starts an application with the given tenants, and removes its files with it.</summary>
    internal static async Task<TenancyWebApp> StartWithTenantsAsync(params string[] codes)
    {
        var workspace = await TenancyWorkspace.CreateAsync().ConfigureAwait(false);
        await workspace.CreateTenantsAsync(codes).ConfigureAwait(false);
        var app = await StartAsync(workspace).ConfigureAwait(false);
        app.owned = workspace;
        return app;
    }

    internal static async Task<TenancyWebApp> StartAsync(
        TenancyWorkspace workspace, Action<IServiceCollection>? services = null, bool withMiddleware = true, params IServiceProviderModule[] modules)
    {
        var definition = workspace.Define(modules)
            .WithMiddleware(pipeline =>
            {
                if (withMiddleware)
                    pipeline.UseTenancy();
                pipeline.UseCookies();
            });
        var web = definition.CreateWeb(
            ["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"],
            new ApplicationBuilderOptions
            {
                Services = collection =>
                {
                    collection.AddTransient(provider => new TenantItemsController(provider.GetRequiredService<ITenancy>(), provider));
                    TestRoutes.Controllers(typeof(TenantItemsController))(collection);
                    services?.Invoke(collection);
                },
                Middleware = SignInFromHeader,
            },
            workspace.Root);
        await web.StartAsync(TenancyWorkspace.Token).ConfigureAwait(false);
        return new TenancyWebApp(web);
    }

    internal async Task<(int Status, string Body, HttpResponseMessage Response)> SendAsync(
        string method, string host, string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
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
