using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Testing;

/// <summary>Extension methods for starting a <see cref="TestClient"/> and sending TOON requests.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP test client intentionally accepts string URLs like Laravel's HTTP test helpers.")]
public static class TestClientExtensions
{
    /// <summary>Starts <paramref name="app"/> on its configured address and returns a <see cref="TestClient"/> disposed when <paramref name="app"/> stops.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The SocketsHttpHandler is owned by HttpClient, which is disposed when the application stops.")]
    public static async Task<TestClient> StartTestClientAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var baseAddress = new Uri(app.Urls.Single());
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler, disposeHandler: true) { BaseAddress = baseAddress };
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        return new TestClient(client, app.Services);
    }

    public static Task<TestResponse> GetToonAsync(this TestClient client, string url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.SendToonAsync(HttpMethod.Get, url, null, cancellationToken);
    }

    public static Task<TestResponse> PostToonAsync(this TestClient client, string url, object? body = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.SendToonAsync(HttpMethod.Post, url, body, cancellationToken);
    }

    public static Task<TestResponse> PutToonAsync(this TestClient client, string url, object? body = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.SendToonAsync(HttpMethod.Put, url, body, cancellationToken);
    }

    public static Task<TestResponse> PatchToonAsync(this TestClient client, string url, object? body = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.SendToonAsync(HttpMethod.Patch, url, body, cancellationToken);
    }
}
