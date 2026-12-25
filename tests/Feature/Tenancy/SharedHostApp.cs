using Larasharp.Framework.Authentication;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>An application whose tenants <c>aa</c> and <c>bb</c> also share the host <c>api.example.com</c>.</summary>
internal sealed class SharedHostApp : IAsyncDisposable
{
    internal const string Host = "api.example.com";
    internal const string Header = "X-Customer";

    private SharedHostApp(TenancyWorkspace workspace, TenancyWebApp web)
    {
        Workspace = workspace;
        Web = web;
    }

    internal TenancyWorkspace Workspace { get; }

    internal TenancyWebApp Web { get; }

    internal static async Task<SharedHostApp> StartAsync(
        Action<IServiceCollection>? services = null,
        Action<IApplicationBuilder>? middleware = null,
        string header = Header,
        params IServiceProviderModule[] modules)
    {
        var workspace = await TenancyWorkspace.CreateAsync(
            environment: $"JWT_SECRET={new string('k', 48)}\nTENANCY_SHARED_HOSTS={Host}\nTENANCY_HEADER={header}").ConfigureAwait(false);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        var web = await TenancyWebApp.StartAsync(
            workspace,
            collection =>
            {
                collection.AddTransient(provider => new TenantCredentialsController(provider));
                collection.AddTransient(provider => new CentralCredentialsController(provider));
                collection.AddTransient(provider => new SharedHostController(provider.GetRequiredService<ITenancy>()));
                services?.Invoke(collection);
            },
            pipeline =>
            {
                if (middleware is null)
                    pipeline.UseTenancy();
                else
                    middleware(pipeline);
                pipeline.UseCookies();
            },
            controllers: [typeof(TenantCredentialsController), typeof(CentralCredentialsController), typeof(SharedHostController)],
            modules: [new JwtAuthenticationServiceProvider(), .. modules]).ConfigureAwait(false);
        return new SharedHostApp(workspace, web);
    }

    internal static (string Name, string Value) Bearer(string token) => ("Authorization", "Bearer " + token);

    internal static (string Name, string Value) Origin(string host) => ("Origin", "https://" + host);

    internal static (string Name, string Value) Code(string code) => (Header, code);

    /// <summary>Issues an access token on the hostname of a tenant or of the central routes.</summary>
    internal async Task<string> IssueAsync(string host)
    {
        var token = await Web.GetAsync(host, TenantCredentialsController.PathFor(host) + "access").ConfigureAwait(false);
        Assert.True(token.Length > 20, token);
        return token;
    }

    internal Task<string> GetAsync(string path, params (string Name, string Value)[] headers) => Web.GetAsync(Host, path, headers);

    internal Task<(int Status, string Body, HttpResponseMessage Response)> SendAsync(
        string method, string path, params (string Name, string Value)[] headers) => Web.SendAsync(method, Host, path, headers);

    public async ValueTask DisposeAsync()
    {
        await Web.DisposeAsync().ConfigureAwait(false);
        await Workspace.DisposeAsync().ConfigureAwait(false);
    }
}
