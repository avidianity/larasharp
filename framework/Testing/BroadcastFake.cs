using System.Security.Claims;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Testing;

/// <summary>Captures broadcasts in memory for assertions without sending them over a transport.</summary>
public sealed class BroadcastFake : IBroadcaster, IBroadcastDriver
{
    private static readonly RecordOnlyEncrypter Encrypter = new();
    private readonly ArrayBroadcastDriver driver = new(Encrypter);
    private readonly BroadcastManager manager;

    public BroadcastFake()
    {
        manager = new BroadcastManager(driver, encrypter: Encrypter);
    }

    /// <inheritdoc />
    public string Name => driver.Name;

    /// <summary>Gets all recorded broadcasts in order.</summary>
    public IReadOnlyList<BroadcastRecord> Recorded => driver.Sent;

    /// <summary>Replaces <see cref="IBroadcaster"/> and <see cref="IBroadcastDriver"/> in DI with a shared fake.</summary>
    public static BroadcastFake Register(IServiceCollection services)
    {
        var fake = new BroadcastFake();
        FakeRegistration.RegisterShared<IBroadcastDriver, BroadcastFake>(services, fake);
        FakeRegistration.RegisterShared<IBroadcaster, BroadcastFake>(services, fake);
        services.TryAddSingleton<IBroadcastEncrypter>(Encrypter);
        return fake;
    }

    /// <inheritdoc />
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        string? connection = null,
        CancellationToken cancellationToken = default) =>
        manager.BroadcastAsync(channels, eventName, payload, socketId, connection: null, cancellationToken);

    /// <inheritdoc />
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        string? connection,
        string? eventTypeName,
        CancellationToken cancellationToken = default) =>
        manager.BroadcastAsync(channels, eventName, payload, socketId, connection: null, eventTypeName, cancellationToken);

    /// <inheritdoc />
    Task IBroadcastDriver.BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        CancellationToken cancellationToken) =>
        driver.BroadcastAsync(channels, eventName, payload, socketId, cancellationToken);

    /// <inheritdoc />
    public Task BroadcastEventAsync(
        IShouldBroadcast broadcastEvent,
        string? socketId = null,
        CancellationToken cancellationToken = default) =>
        manager.BroadcastEventAsync(broadcastEvent, socketId, cancellationToken);

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        ClaimsPrincipal? user,
        string channelName,
        string socketId,
        CancellationToken cancellationToken = default) =>
        manager.AuthorizeAsync(user, channelName, socketId, cancellationToken);

    /// <inheritdoc />
    Task<BroadcastAuthResult> IBroadcastDriver.AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData,
        CancellationToken cancellationToken) =>
        driver.AuthorizeAsync(channelName, socketId, channelData, cancellationToken);

    /// <inheritdoc />
    public IBroadcastChannelRegistry Channels => manager.Channels;

    /// <inheritdoc />
    public IBroadcastDriver Connection(string? name = null) => this;

    /// <inheritdoc />
    public string? GetCurrentSocketId() => manager.GetCurrentSocketId();

    /// <inheritdoc />
    public IDisposable SetCurrentSocketId(string? socketId) => manager.SetCurrentSocketId(socketId);

    /// <summary>Lists recorded broadcasts matching event type <typeparamref name="T"/>.</summary>
    public IReadOnlyList<BroadcastRecord> SentOf<T>(Func<BroadcastRecord, bool>? filter = null)
        where T : IShouldBroadcast =>
        [.. Recorded.Where(record =>
            (record.EventType == typeof(T)
                || string.Equals(record.EventTypeName, typeof(T).FullName, StringComparison.Ordinal)
                || (record.EventType is null && record.EventTypeName is null && string.Equals(record.EventName, typeof(T).Name, StringComparison.Ordinal)))
            && (filter is null || filter(record)))];

    /// <summary>Lists recorded broadcasts matching <paramref name="eventName"/>.</summary>
    public IReadOnlyList<BroadcastRecord> SentNamed(string eventName, Func<BroadcastRecord, bool>? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        return [.. Recorded.Where(record =>
            string.Equals(record.EventName, eventName, StringComparison.Ordinal)
            && (filter is null || filter(record)))];
    }

    /// <summary>Throws unless a broadcast for <typeparamref name="T"/> was recorded.</summary>
    public void AssertSent<T>(Func<BroadcastRecord, bool>? filter = null)
        where T : IShouldBroadcast =>
        FakeCheck.That(SentOf<T>(filter).Count > 0, $"Expected broadcast event {typeof(T).Name} to be sent.");

    /// <summary>Throws unless a broadcast matching <paramref name="eventName"/> was recorded.</summary>
    public void AssertSent(string eventName, Func<BroadcastRecord, bool>? predicate = null) =>
        FakeCheck.That(SentNamed(eventName, predicate).Count > 0, $"Expected broadcast event '{eventName}' to be sent.");

    /// <summary>Throws if a broadcast for <typeparamref name="T"/> was recorded.</summary>
    public void AssertNotSent<T>(Func<BroadcastRecord, bool>? filter = null)
        where T : IShouldBroadcast =>
        FakeCheck.That(SentOf<T>(filter).Count == 0, $"Unexpected broadcast event {typeof(T).Name}.");

    /// <summary>Throws if a broadcast matching <paramref name="eventName"/> was recorded.</summary>
    public void AssertNotSent(string eventName, Func<BroadcastRecord, bool>? predicate = null) =>
        FakeCheck.That(SentNamed(eventName, predicate).Count == 0, $"Unexpected broadcast event '{eventName}'.");

    /// <summary>Throws if any broadcast was recorded.</summary>
    public void AssertNothingSent() =>
        FakeCheck.That(Recorded.Count == 0, $"Expected no broadcasts, found {Recorded.Count}.");

    /// <summary>Throws unless a broadcast was recorded on <paramref name="channel"/>.</summary>
    public void AssertSentOn(string channel, Func<BroadcastRecord, bool>? predicate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        var matched = Recorded.Any(record =>
            record.Channels.Contains(channel, StringComparer.Ordinal)
            && (predicate is null || predicate(record)));
        FakeCheck.That(matched, $"Expected a broadcast on channel '{channel}'.");
    }

    /// <summary>Throws unless <typeparamref name="T"/> was broadcast the exact number of times.</summary>
    public void AssertSentTimes<T>(int times, Func<BroadcastRecord, bool>? filter = null)
        where T : IShouldBroadcast =>
        AssertCountEqual(SentOf<T>(filter).Count, times, typeof(T).Name);

    /// <summary>Throws unless <paramref name="eventName"/> was broadcast the exact number of times.</summary>
    public void AssertSentTimes(string eventName, int times, Func<BroadcastRecord, bool>? predicate = null) =>
        AssertCountEqual(SentNamed(eventName, predicate).Count, times, $"'{eventName}'");

    /// <summary>Clears all recorded broadcasts.</summary>
    public void Reset() => driver.Clear();

    private static void AssertCountEqual(int actual, int expected, string subject) =>
        FakeCheck.That(actual == expected, $"Expected {expected} broadcast(s) of {subject}, found {actual}.");

    /// <summary>Lets the fake record events on encrypted channels without the encryption package, and never returns plain text to a real driver.</summary>
    private sealed class RecordOnlyEncrypter : IBroadcastEncrypter
    {
        public string Encrypt(string channelName, string payloadJson) =>
            throw new NotSupportedException("BroadcastFake records payloads and encrypts nothing. Register EncryptionBroadcastingServiceProvider to test encryption.");
    }
}
