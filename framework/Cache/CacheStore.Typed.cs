using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Cache;

public sealed partial class CacheStore
{
    public Task<T?> GetAsync<T>(string key, JsonSerializerOptions? options = null) =>
        GetAsync<T>(key, options, CancellationToken.None);

    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken) =>
        GetAsync<T>(key, (JsonSerializerOptions?)null, cancellationToken);

    public async Task<T?> GetAsync<T>(string key, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        Deserialize<T>(await GetAsync(key, cancellationToken).ConfigureAwait(false), options);

    public async Task<T?> GetAsync<T>(string key, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        var raw = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        return raw is null ? default : JsonSerializer.Deserialize(raw, jsonTypeInfo);
    }

    public Task PutAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options = null) =>
        PutAsync(key, Serialize(value, options), ttl, CancellationToken.None);

    public Task PutAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken) =>
        PutAsync(key, Serialize(value, options: null), ttl, cancellationToken);

    public Task PutAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        PutAsync(key, Serialize(value, options), ttl, cancellationToken);

    public Task PutAsync<T>(string key, T value, TimeSpan ttl, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return PutAsync(key, JsonSerializer.Serialize(value, jsonTypeInfo), ttl, cancellationToken);
    }

    public Task<T?> PullAsync<T>(string key, JsonSerializerOptions? options = null) =>
        ReadJsonAsync<T>(CacheVerb.Forget, key, options, CancellationToken.None);

    public Task<T?> PullAsync<T>(string key, CancellationToken cancellationToken) =>
        ReadJsonAsync<T>(CacheVerb.Forget, key, options: null, cancellationToken);

    public Task<T?> PullAsync<T>(string key, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        ReadJsonAsync<T>(CacheVerb.Forget, key, options, cancellationToken);

    public Task<T?> PullAsync<T>(string key, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken = default) =>
        ReadJsonAsync(CacheVerb.Forget, key, jsonTypeInfo, cancellationToken);

    public Task<bool> AddAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options = null) =>
        AddAsync(key, Serialize(value, options), ttl, CancellationToken.None);

    public Task<bool> AddAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken) =>
        AddAsync(key, Serialize(value, options: null), ttl, cancellationToken);

    public Task<bool> AddAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        AddAsync(key, Serialize(value, options), ttl, cancellationToken);

    public Task<bool> AddAsync<T>(string key, T value, TimeSpan ttl, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return AddAsync(key, JsonSerializer.Serialize(value, jsonTypeInfo), ttl, cancellationToken);
    }

    public Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return RememberAsync(key, ttl, _ => factory(), options, cancellationToken);
    }

    public Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return RememberAsync(key, ttl, _ => factory(), jsonTypeInfo, cancellationToken);
    }

    public Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        RememberJsonAsync(key, ttl, factory, v => Serialize(v, options), raw => Deserialize<T>(raw, options)!, cancellationToken);

    public Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return RememberJsonAsync(
            key,
            ttl,
            factory,
            v => JsonSerializer.Serialize(v, jsonTypeInfo),
            raw => JsonSerializer.Deserialize(raw, jsonTypeInfo)!,
            cancellationToken);
    }

    /// <summary>
    /// Stale-while-revalidate caching: serves fresh hits directly, serves stale hits while refreshing
    /// once under a single-flight lock, and computes synchronously on miss.
    /// </summary>
    /// <remarks>
    /// The refresh can outlive the caller. Use the overload whose factory receives services when the factory needs any.
    /// </remarks>
    public Task<T> FlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options = null,
        Action<Task>? onBackgroundRefresh = null) =>
        RunFlexibleAsync(key, freshTtl, staleTtl, factory, options, onBackgroundRefresh);

    public Task<T> FlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonTypeInfo<T> jsonTypeInfo,
        Action<Task>? onBackgroundRefresh = null)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return RunFlexibleAsync(key, freshTtl, staleTtl, factory, jsonTypeInfo, onBackgroundRefresh);
    }

    /// <summary>Stale-while-revalidate caching with a factory that receives the services of its own scope.</summary>
    /// <remarks>The scope belongs to the tenant of the caller, and it lives until the factory finishes.</remarks>
    public Task<T> FlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<IServiceProvider, Task<T>> factory,
        JsonSerializerOptions? options = null,
        Action<Task>? onBackgroundRefresh = null) =>
        RunFlexibleScopedAsync(key, freshTtl, staleTtl, factory, options, onBackgroundRefresh);

    public Task<T> FlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<IServiceProvider, Task<T>> factory,
        JsonTypeInfo<T> jsonTypeInfo,
        Action<Task>? onBackgroundRefresh = null)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return RunFlexibleScopedAsync(key, freshTtl, staleTtl, factory, jsonTypeInfo, onBackgroundRefresh);
    }

    private async Task<T?> ReadJsonAsync<T>(CacheVerb verb, string key, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        Deserialize<T>(await RunAsync(verb, key, cancellationToken: cancellationToken).ConfigureAwait(false), options);

    private async Task<T?> ReadJsonAsync<T>(CacheVerb verb, string key, JsonTypeInfo<T> jsonTypeInfo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        var raw = await RunAsync(verb, key, cancellationToken: cancellationToken).ConfigureAwait(false);
        return raw is null ? default : JsonSerializer.Deserialize(raw, jsonTypeInfo);
    }

    private async Task<T> RememberJsonAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        Func<T, string> serialize,
        Func<string, T> deserialize,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        CacheOperation.CheckLifetime(ttl);
        var raw = await RememberFlight.ExecuteAsync(
            this,
            backend,
            scope,
            time,
            key,
            ttl,
            async ct => serialize(await factory(ct).ConfigureAwait(false)),
            cancellationToken).ConfigureAwait(false);
        return deserialize(raw);
    }

    private Task<T> RunFlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        object? serializerConfig,
        Action<Task>? onBackgroundRefresh)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return CreateFlexible<T>(key, freshTtl, staleTtl, serializerConfig).GetAsync(factory, onBackgroundRefresh);
    }

    private Task<T> RunFlexibleScopedAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<IServiceProvider, Task<T>> factory,
        object? serializerConfig,
        Action<Task>? onBackgroundRefresh)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return CreateFlexible<T>(key, freshTtl, staleTtl, serializerConfig).GetAsync(factory, onBackgroundRefresh);
    }

    private FlexibleValue<T> CreateFlexible<T>(string key, TimeSpan freshTtl, TimeSpan staleTtl, object? serializerConfig)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        CacheOperation.CheckLifetime(freshTtl);
        CacheOperation.CheckLifetime(staleTtl);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(staleTtl, freshTtl);
        if (serializerConfig is JsonTypeInfo<T> typeInfo)
            return new(this, services, key, freshTtl, staleTtl, v => JsonSerializer.Serialize(v, typeInfo), raw => JsonSerializer.Deserialize(raw, typeInfo));
        var options = serializerConfig as JsonSerializerOptions;
        return new(this, services, key, freshTtl, staleTtl, v => Serialize(v, options), raw => Deserialize<T>(raw, options));
    }

    private static string Serialize<T>(T value, JsonSerializerOptions? options) =>
        JsonSerializer.Serialize(value, options);

    private static T? Deserialize<T>(string? raw, JsonSerializerOptions? options) =>
        raw is null ? default : JsonSerializer.Deserialize<T>(raw, options);
}
