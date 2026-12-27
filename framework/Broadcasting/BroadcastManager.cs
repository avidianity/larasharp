using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Coordinates broadcast drivers, channel authorization, and ambient socket ID tracking.</summary>
public sealed class BroadcastManager : IBroadcaster
{
    private static readonly AsyncLocal<string?> CurrentSocketId = new();

    private readonly IServiceProvider services;
    private readonly IServiceScopeFactory? scopeFactory;
    private readonly IBroadcastChannelRegistry channels;
    private readonly string defaultConnection;
    private readonly IBroadcastEncrypter? encrypter;
    private readonly Dictionary<string, IBroadcastDriver> explicitDrivers = new(StringComparer.Ordinal);

    public BroadcastManager(
        IServiceProvider services,
        IBroadcastChannelRegistry channels,
        string defaultConnection = "null")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultConnection);
        this.services = services;
        scopeFactory = services.GetService<IServiceScopeFactory>();
        encrypter = services.GetService<IBroadcastEncrypter>();
        this.channels = channels;
        this.defaultConnection = defaultConnection;
    }

    /// <summary>Creates a standalone manager backed by explicit driver instances without DI.</summary>
    public BroadcastManager(
        IBroadcastDriver defaultDriver,
        IBroadcastChannelRegistry? channels = null,
        IEnumerable<IBroadcastDriver>? additionalDrivers = null,
        IBroadcastEncrypter? encrypter = null)
    {
        ArgumentNullException.ThrowIfNull(defaultDriver);
        services = EmptyServiceProvider.Instance;
        this.channels = channels ?? new BroadcastChannelRegistry();
        this.encrypter = encrypter;
        defaultConnection = defaultDriver.Name;
        explicitDrivers[defaultDriver.Name] = defaultDriver;
        if (additionalDrivers is not null)
        {
            foreach (var driver in additionalDrivers)
                explicitDrivers[driver.Name] = driver;
        }
    }

    /// <inheritdoc />
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        string? connection = null,
        CancellationToken cancellationToken = default) =>
        BroadcastCoreAsync(channels, eventName, payload, socketId, connection, eventType: null, eventTypeName: null, cancellationToken);

    /// <inheritdoc />
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        string? connection,
        string? eventTypeName,
        CancellationToken cancellationToken = default) =>
        BroadcastCoreAsync(channels, eventName, payload, socketId, connection, eventType: null, eventTypeName, cancellationToken);

    /// <inheritdoc />
    public Task BroadcastEventAsync(
        IShouldBroadcast broadcastEvent,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(broadcastEvent);
        if (!BroadcastPayloadBuilder.TryBuildEnvelope(broadcastEvent, GetCurrentSocketId, socketId, out var envelope))
            return Task.CompletedTask;
        var type = broadcastEvent.GetType();
        return BroadcastCoreAsync(envelope.Channels, envelope.EventName, envelope.Payload, envelope.SocketId, envelope.Connection, type, type.FullName, cancellationToken);
    }

    private async Task BroadcastCoreAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        string? connection,
        Type? eventType,
        string? eventTypeName,
        CancellationToken cancellationToken)
    {
        var message = new BroadcastMessage(channels, eventName, payload, encrypter, socketId, eventType, eventTypeName);
        if (message.Channels.Count == 0)
            return;

        var driver = Connection(connection);
        var start = Stopwatch.GetTimestamp();
        using var activity = BroadcastingTelemetry.StartBroadcast(driver.Name, eventName, message.Channels.Count);
        try
        {
            message.SelectedDriver = driver;
            if (driver is not ILocalBroadcastDriver)
                message.EnsurePrepared();
            await driver.BroadcastAsync(message, cancellationToken).ConfigureAwait(false);
            BroadcastingTelemetry.RecordSuccess(driver.Name, eventName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BroadcastingTelemetry.RecordError(activity, driver.Name, eventName, Stopwatch.GetElapsedTime(start).TotalMilliseconds, error);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<BroadcastAuthResult> AuthorizeAsync(
        ClaimsPrincipal? user,
        string channelName,
        string socketId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);

        if (user?.Identity?.IsAuthenticated != true)
            return BroadcastAuthResult.Denied();
        if (!channels.TryMatch(channelName, out var match))
            return BroadcastAuthResult.Denied();

        var outcome = await InvokeAuthorizerAsync(match, user, cancellationToken).ConfigureAwait(false);
        if (outcome is null or false)
            return BroadcastAuthResult.Denied();

        object? channelData = null;
        if (Channel.IsPresence(channelName))
        {
            if (outcome is bool)
                return BroadcastAuthResult.Denied();
            channelData = BuildPresenceChannelData(user, outcome);
        }

        return await Connection().AuthorizeAsync(channelName, socketId, channelData, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IBroadcastChannelRegistry Channels => channels;

    /// <inheritdoc />
    public void RegisterChannel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> authorizer) =>
        channels.Channel(pattern, authorizer);

    /// <inheritdoc />
    public void RegisterChannel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, bool> authorizer) =>
        channels.Channel(pattern, authorizer);

    /// <inheritdoc />
    public void RegisterChannel<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TChannel>(string pattern)
        where TChannel : class, IBroadcastChannel =>
        channels.Channel<TChannel>(pattern);

    /// <inheritdoc />
    public IBroadcastDriver Connection(string? name = null)
    {
        var target = string.IsNullOrWhiteSpace(name) ? defaultConnection : name;
        if (explicitDrivers.TryGetValue(target, out var direct))
            return direct;
        if (services.GetKeyedService<IBroadcastDriver>(target) is { } keyed)
            return keyed;
        var isDefault = string.Equals(target, defaultConnection, StringComparison.Ordinal);
        if (isDefault && services.GetService<IBroadcastDriver>() is { } fallback)
            return fallback;
        if (string.IsNullOrWhiteSpace(name))
            services.CheckDriver<IBroadcastDriver>("BROADCAST_CONNECTION", target);
        else
            services.CheckDriver<IBroadcastDriver>("BROADCAST_CONNECTION", target, "Broadcast connection");
        return services.GetRequiredKeyedService<IBroadcastDriver>(target);
    }

    /// <inheritdoc />
    public string? GetCurrentSocketId() => CurrentSocketId.Value;

    /// <inheritdoc />
    public IDisposable SetCurrentSocketId(string? socketId)
    {
        var previous = CurrentSocketId.Value;
        CurrentSocketId.Value = string.IsNullOrWhiteSpace(socketId) ? null : socketId;
        return new SocketScope(previous);
    }

    private async Task<object?> InvokeAuthorizerAsync(BroadcastChannelMatch match, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (scopeFactory is null)
            return await match.InvokeAsync(services, user, match.Parameters, cancellationToken).ConfigureAwait(false);

        var scope = scopeFactory.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        return await match.InvokeAsync(scope.ServiceProvider, user, match.Parameters, cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, object?> BuildPresenceChannelData(ClaimsPrincipal user, object userInfo) =>
        new(StringComparer.Ordinal)
        {
            ["user_id"] = ExtractUserId(user, userInfo),
            ["user_info"] = userInfo,
        };

    private static string ExtractUserId(ClaimsPrincipal user, object userInfo)
    {
        var claimId = user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue("sub");
        if (!string.IsNullOrWhiteSpace(claimId))
            return claimId;

        if (userInfo is IEnumerable<KeyValuePair<string, object?>> entries)
        {
            foreach (var (key, value) in entries)
            {
                if ((key is "id" or "user_id") && value is not null)
                {
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }
        }

        var name = user.Identity?.Name;
        if (!string.IsNullOrWhiteSpace(name))
            return name;

        throw new InvalidOperationException("Presence channel authorization requires a NameIdentifier or sub claim.");
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        internal static readonly EmptyServiceProvider Instance = new();
        public object? GetService(Type serviceType) => null;
    }

    private sealed class SocketScope(string? previous) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            CurrentSocketId.Value = previous;
        }
    }
}
