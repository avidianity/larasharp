using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Middleware;
using Microsoft.Net.Http.Headers;

namespace Larasharp.Framework.Testing;

/// <summary>Immutable Laravel-style HTTP feature-test client returning fluent <see cref="TestResponse"/> assertions.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP test client intentionally accepts string URLs like Laravel's HTTP test helpers.")]
public sealed class TestClient
{
    private static readonly JsonSerializerOptions DefaultJsonOptions = CreateDefaultJsonOptions();
    private static readonly ImmutableDictionary<string, string> EmptyHeaders =
        ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient httpClient;
    private readonly IServiceProvider? services;
    private readonly JsonSerializerOptions jsonOptions;
    private readonly ImmutableDictionary<string, string> headers;
    private readonly ImmutableArray<KeyValuePair<string, string?>> query;
    private readonly string? tenant;
    private readonly Action<string, TestResponse>? observer;

    public TestClient(HttpClient httpClient, IServiceProvider? services = null, JsonSerializerOptions? jsonOptions = null)
        : this(httpClient ?? throw new ArgumentNullException(nameof(httpClient)), services, jsonOptions ?? DefaultJsonOptions, EmptyHeaders, [], tenant: null, observer: null)
    {
    }

    private TestClient(
        HttpClient httpClient,
        IServiceProvider? services,
        JsonSerializerOptions jsonOptions,
        ImmutableDictionary<string, string> headers,
        ImmutableArray<KeyValuePair<string, string?>> query,
        string? tenant,
        Action<string, TestResponse>? observer)
    {
        this.httpClient = httpClient;
        this.services = services;
        this.jsonOptions = jsonOptions;
        this.headers = headers;
        this.query = query;
        this.tenant = tenant;
        this.observer = observer;
    }

    /// <summary>Sends subsequent requests to <paramref name="hostname"/>, still on the address of the test server.</summary>
    public TestClient ForHost(string hostname)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostname);
        return new TestClient(httpClient, services, jsonOptions, headers.SetItem(HeaderNames.Host, hostname), query, tenant: null, observer);
    }

    /// <summary>Sends subsequent requests to a tenant of the <c>Larasharp.Tenancy</c> package, at its first hostname.</summary>
    /// <remarks>
    /// After <see cref="ForHost"/> with a host of <c>TENANCY_SHARED_HOSTS</c>, the requests stay on that host.
    /// They then name the tenant with the header of <c>TENANCY_HEADER</c>, or else with <c>Origin</c>.
    /// Your own value of that header wins.
    /// </remarks>
    public TestClient ForTenant(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new TestClient(httpClient, services, jsonOptions, headers, query, code, observer);
    }

    internal IServiceProvider? Services => services;

    /// <summary>Reports every response of the returned client, and of the clients made from it.</summary>
    internal TestClient Observe(Action<string, TestResponse> watch) =>
        new(httpClient, services, jsonOptions, headers, query, tenant, watch);

    public TestClient WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return Clone(headers: headers.SetItem(name, value));
    }

    public TestClient WithHeaders(IEnumerable<KeyValuePair<string, string>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var builder = headers.ToBuilder();
        foreach (var (name, value) in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(value);
            builder[name] = value;
        }
        return Clone(headers: builder.ToImmutable());
    }

    public TestClient WithoutHeader(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Clone(headers: headers.Remove(name));
    }

    public TestClient WithToken(string token, string scheme = "Bearer")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        return WithHeader("Authorization", $"{scheme} {token}");
    }

    public TestClient WithBearerToken(string token) => WithToken(token, "Bearer");

    public TestClient WithoutBearerToken() => WithoutHeader("Authorization");

    public TestClient WithBasicAuth(string username, string password)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        return WithToken(encoded, "Basic");
    }

    public TestClient WithIdempotencyKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return WithHeader(IdempotencyMiddleware.Header, key);
    }

    public TestClient Accept(string mediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        return WithHeader("Accept", mediaType);
    }

    public TestClient AcceptJson() => Accept(MediaTypes.Json);
    public TestClient AcceptToon() => Accept(MediaTypes.Toon);

    public TestClient WithQuery(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Clone(query: query.Add(new KeyValuePair<string, string?>(key, value)));
    }

    public TestClient WithQuery(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var builder = query.ToBuilder();
        foreach (var pair in parameters)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            builder.Add(pair);
        }
        return Clone(query: builder.ToImmutable());
    }

    /// <summary>Authenticates subsequent requests as <paramref name="principal"/> using <see cref="TestAuth"/>.</summary>
    public TestClient ActingAs(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var store = services?.GetService<TestAuthStore>()
            ?? throw new InvalidOperationException(
                "TestAuth is not configured on this application. Call TestAuth.Configure(services) and TestAuth.Use(app) to use ActingAs.");
        return WithHeader(TestAuth.HeaderName, store.Register(principal));
    }

    /// <summary>Authenticates subsequent requests as a user with the given ID, optional roles, and optional claims.</summary>
    public TestClient ActingAs(
        string userId,
        IEnumerable<string>? roles = null,
        IEnumerable<Claim>? claims = null,
        string authenticationType = "Test")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationType);
        var list = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        if (roles is not null)
        {
            list.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        }
        if (claims is not null)
        {
            list.AddRange(claims);
        }
        return ActingAs(new ClaimsPrincipal(new ClaimsIdentity(list, authenticationType)));
    }

    /// <summary>Clears any <see cref="ActingAs(ClaimsPrincipal)"/> identity and <c>Authorization</c> header.</summary>
    public TestClient AsGuest() => Clone(headers: headers.Remove(TestAuth.HeaderName).Remove("Authorization"));

    public Task<TestResponse> GetAsync(string url, CancellationToken cancellationToken = default) =>
        SendPendingAsync(BuildPending(), HttpMethod.Get, url, null, cancellationToken);

    public Task<TestResponse> GetJsonAsync(string url, CancellationToken cancellationToken = default) =>
        SendJsonAsync(HttpMethod.Get, url, null, cancellationToken);

    public Task<TestResponse> PostJsonAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendJsonAsync(HttpMethod.Post, url, body, cancellationToken);

    public async Task<TestResponse> PostMultipartAsync(
        string url,
        Action<MultipartFormDataContent> configure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        using var form = new MultipartFormDataContent();
        configure(form);
        return await SendAsync(HttpMethod.Post, url, form, cancellationToken).ConfigureAwait(false);
    }

    public Task<TestResponse> PutJsonAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendJsonAsync(HttpMethod.Put, url, body, cancellationToken);

    public Task<TestResponse> HeadAsync(string url, CancellationToken cancellationToken = default) =>
        SendPendingAsync(BuildPending(), HttpMethod.Head, url, null, cancellationToken);

    public Task<TestResponse> PatchJsonAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendJsonAsync(HttpMethod.Patch, url, body, cancellationToken);

    public Task<TestResponse> SendAsync(HttpMethod method, string url, HttpContent? content = null, CancellationToken cancellationToken = default) =>
        SendPendingAsync(BuildPending(), method, url, content, cancellationToken);

    public Task<TestResponse> DeleteJsonAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendJsonAsync(HttpMethod.Delete, url, body, cancellationToken);

    public Task<TestResponse> SendJsonAsync(HttpMethod method, string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendPendingAsync(BuildPending(MediaTypes.Json).AsJson(), method, url, body, cancellationToken);

    public Task<TestResponse> SendToonAsync(HttpMethod method, string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendPendingAsync(BuildPending(MediaTypes.Toon).AsToon(), method, url, body, cancellationToken);

    private PendingHttpRequest BuildPending(string? defaultAccept = null)
    {
        var pending = new PendingHttpRequest(_ => httpClient, jsonOptions);
        if (defaultAccept is not null && !headers.ContainsKey("Accept"))
            pending = pending.Accept(defaultAccept);
        if (!headers.IsEmpty)
            pending = pending.WithHeaders(headers);
        if (!query.IsDefaultOrEmpty)
            pending = pending.WithQuery(query);
        return pending;
    }

    private async Task<TestResponse> SendPendingAsync(
        PendingHttpRequest pending,
        HttpMethod method,
        string url,
        object? body,
        CancellationToken cancellationToken)
    {
        if (tenant is not null)
            pending = pending.WithHeaders(await FindTenantHeadersAsync(tenant, cancellationToken).ConfigureAwait(false));
        var response = await pending.SendAsync(method, url, body, cancellationToken).ConfigureAwait(false);
        var result = new TestResponse(response, jsonOptions);
        observer?.Invoke($"{method} {url}", result);
        return result;
    }

    private async Task<Dictionary<string, string>> FindTenantHeadersAsync(string code, CancellationToken cancellationToken)
    {
        var gateway = services?.GetService<ITenantGateway>()
            ?? throw new InvalidOperationException("This application has no tenants. Register TenancyServiceProvider to use ForTenant.");
        var found = await gateway.FindHeadersAsync(code, headers.GetValueOrDefault(HeaderNames.Host), cancellationToken).ConfigureAwait(false);
        return found.Where(header => header.Key == HeaderNames.Host || !headers.ContainsKey(header.Key)).ToDictionary();
    }

    private TestClient Clone(
        ImmutableDictionary<string, string>? headers = null,
        ImmutableArray<KeyValuePair<string, string?>>? query = null) =>
        new(httpClient, services, jsonOptions, headers ?? this.headers, query ?? this.query, tenant, observer);

    private static JsonSerializerOptions CreateDefaultJsonOptions()
    {
        var options = new JsonSerializerOptions();
        HttpKernel.Json(options);
        return options;
    }
}
