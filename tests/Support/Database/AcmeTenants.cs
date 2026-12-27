using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using System.Net;

namespace Larasharp.Tests.Support.Database;

/// <summary>
/// A small application with one <c>acme</c> database for each tenant. <c>/own/x</c> stores x in the database of the request, and <c>/aa/x</c>
/// always in the database of tenant <c>aa</c>, as an application with a leak does.
/// </summary>
internal sealed class AcmeTenants : HttpMessageHandler, ITenantGateway, IAsyncDisposable
{
    private const string Header = "X-Tenant";

    private readonly Dictionary<string, DatabaseConnection> databases = new(StringComparer.Ordinal);
    private readonly ServiceProvider services;
    private readonly HttpClient http;

    private AcmeTenants(IDatabaseManager manager, string[] codes)
    {
        var central = (SqliteConnectionOptions)manager.CentralOptions;
        foreach (var code in codes)
        {
            File.Create(Path.Combine(central.BasePath!, code + ".db")).Dispose();
            databases.Add(code, manager.CreateConnection(central with { Name = code, Database = code + ".db" }));
        }
        var collection = new ServiceCollection();
        collection.AddSingleton<ITenantGateway>(this);
        CacheFake.Register(collection);
        FilesystemFake.Register(collection);
        QueueFake.Register(collection);
        BroadcastFake.Register(collection);
        services = collection.BuildServiceProvider();
        http = new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://acme.test") };
        Client = new TestClient(http, services);
    }

    internal TestClient Client { get; }

    internal static async Task<AcmeTenants> CreateAsync(IDatabaseManager manager, params string[] codes)
    {
        var tenants = new AcmeTenants(manager, codes);
        foreach (var database in tenants.databases.Values)
            await database.ExecuteAsync(SqlQuery.Raw("create table items (name text not null)")).ConfigureAwait(false);
        return tenants;
    }

    public Task<IReadOnlyDictionary<string, string>> FindHeadersAsync(string code, string? requestedHost, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal) { [Header] = code });

    public async Task<T> RunAsync<T>(string code, Func<IServiceProvider, Task<T>> action, CancellationToken cancellationToken)
    {
        var scope = new ServiceCollection()
            .AddSingleton<IIsolationScope>(new SettableScope { Current = code })
            .AddSingleton<IDatabaseConnection>(_ => databases[code].CreateScope())
            .BuildServiceProvider();
        await using var lifetime = scope.ConfigureAwait(false);
        return await action(scope).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await services.DisposeAsync().ConfigureAwait(false);
        foreach (var database in databases.Values)
            await database.DisposeAsync().ConfigureAwait(false);
        Dispose();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.Segments;
        var tenant = path[1] == "own/" ? request.Headers.GetValues(Header).Single() : path[1].TrimEnd('/');
        await databases[tenant].ExecuteAsync(SqlQuery.From($"insert into items (name) values ({path[2]})"), cancellationToken).ConfigureAwait(false);
        return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("") };
    }
}
