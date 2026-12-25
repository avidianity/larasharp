using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>One event as every driver receives it, with the data of encrypted channels already encrypted.</summary>
/// <remarks>The data is prepared once, so several drivers can send the same message without encrypting it again.</remarks>
public sealed class BroadcastMessage
{
    private readonly IBroadcastEncrypter? encrypter;
    private readonly IReadOnlyDictionary<string, object?> plainPayload;
    private IReadOnlyList<BroadcastDelivery>? deliveries;

    /// <exception cref="InvalidOperationException">A channel is encrypted and <paramref name="encrypter"/> is null.</exception>
    internal BroadcastMessage(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        IBroadcastEncrypter? encrypter,
        string? socketId,
        Type? eventType = null,
        string? eventTypeName = null)
    {
        ArgumentNullException.ThrowIfNull(channels);
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        RequireEncrypter(channels, encrypter);
        this.encrypter = encrypter;
        Channels = [.. channels];
        EventName = eventName;
        plainPayload = payload;
        SocketId = socketId;
        EventType = eventType;
        EventTypeName = eventTypeName ?? eventType?.FullName;
    }

    /// <summary>Gets the names of all channels, in the order of the event.</summary>
    public IReadOnlyList<string> Channels { get; }

    /// <summary>Gets the event name that clients listen to.</summary>
    public string EventName { get; }

    /// <summary>Gets the socket that must not receive the event, or null.</summary>
    public string? SocketId { get; }

    /// <summary>Gets the full name of the event type, or null for an event without a type.</summary>
    public string? EventTypeName { get; }

    /// <summary>Gets one delivery for each encrypted channel, then one delivery for all other channels.</summary>
    public IReadOnlyList<BroadcastDelivery> Deliveries => deliveries ??= CreateDeliveries();

    internal Type? EventType { get; }

    /// <summary>Gets or sets the driver that the manager chose for this event, or null for a direct call of a driver.</summary>
    internal IBroadcastDriver? SelectedDriver { get; set; }

    /// <summary>Prepares an event for a direct call of a driver, for example in the tests of your own driver.</summary>
    /// <remarks>All encryption happens here, so an event that cannot be encrypted fails before any part of it is sent.</remarks>
    /// <exception cref="ArgumentException">A name holds a control character, or only looks like a private, encrypted or presence channel.</exception>
    /// <exception cref="InvalidOperationException">A channel is encrypted, and the encrypter or its master key is missing.</exception>
    public static BroadcastMessage Prepare(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        IBroadcastEncrypter? encrypter = null,
        string? socketId = null)
    {
        var message = new BroadcastMessage(channels, eventName, payload, encrypter, socketId);
        message.EnsurePrepared();
        return message;
    }

    /// <summary>Returns the payload that nothing encrypted, or null when another driver could read an encrypted channel through the reader.</summary>
    internal IReadOnlyDictionary<string, object?>? PlainPayloadFor(IBroadcastDriver reader) =>
        ReferenceEquals(SelectedDriver, reader) || !Channels.Any(Channel.IsEncryptedPrivate) ? plainPayload : null;

    /// <summary>Encrypts now, in the tenant of the event and before a driver sends any part.</summary>
    internal void EnsurePrepared() => _ = Deliveries;

    /// <summary>Refuses encrypted channels when no encrypter is installed, so their payload never leaves in plain text.</summary>
    internal static void RequireEncrypter(IReadOnlyList<string> channels, IBroadcastEncrypter? encrypter)
    {
        foreach (var channel in channels)
            Channel.RequireSafeName(channel);
        if (encrypter is null && channels.FirstOrDefault(Channel.IsEncryptedPrivate) is { } encrypted)
            throw new InvalidOperationException($"Channel '{encrypted}' needs the package Larasharp.Broadcasting.Encryption.");
    }

    private List<BroadcastDelivery> CreateDeliveries()
    {
        var prepared = new List<BroadcastDelivery>();
        if (Channels.Count == 0)
            return prepared;

        var dataJson = BroadcastPayloadBuilder.SerializePayload(plainPayload);
        foreach (var channel in Channels.Where(Channel.IsEncryptedPrivate))
            prepared.Add(new BroadcastDelivery([channel], encrypter!.Encrypt(channel, dataJson), isEncrypted: true));
        string[] plain = [.. Channels.Where(static channel => !Channel.IsEncryptedPrivate(channel))];
        if (plain.Length > 0)
            prepared.Add(new BroadcastDelivery(plain, dataJson));
        return prepared;
    }
}
