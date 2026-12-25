using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>One payload, ready for the wire, and the channels that receive it.</summary>
/// <param name="Channels">The channels that receive the same data.</param>
/// <param name="DataJson">The JSON payload, encrypted when the channel is encrypted.</param>
public sealed record BroadcastDelivery(IReadOnlyList<string> Channels, string DataJson)
{
    /// <summary>Splits an event into one delivery for each encrypted channel, then one delivery for all other channels.</summary>
    /// <remarks>All encryption happens here, so an event that cannot be encrypted fails before any part of it is sent.</remarks>
    /// <exception cref="InvalidOperationException">A channel is encrypted and <paramref name="encrypter"/> is null.</exception>
    public static IReadOnlyList<BroadcastDelivery> Prepare(
        IReadOnlyList<string> channels,
        IReadOnlyDictionary<string, object?> payload,
        IBroadcastEncrypter? encrypter)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(payload);
        if (channels.Count == 0)
            return [];

        RequireEncrypter(channels, encrypter);
        var dataJson = BroadcastPayloadBuilder.SerializePayload(payload);
        var plain = new List<string>(channels.Count);
        var deliveries = new List<BroadcastDelivery>();
        foreach (var channel in channels)
        {
            if (Channel.IsEncryptedPrivate(channel))
                deliveries.Add(new BroadcastDelivery([channel], (encrypter ?? throw MissingPackage(channel)).Encrypt(channel, dataJson)));
            else
                plain.Add(channel);
        }
        if (plain.Count > 0)
            deliveries.Add(new BroadcastDelivery(plain, dataJson));
        return deliveries;
    }

    /// <summary>Refuses encrypted channels when no encrypter is installed, so their payload never leaves in plain text.</summary>
    /// <exception cref="ArgumentException">A name looks like a private channel but has another letter case or a space around it.</exception>
    /// <exception cref="InvalidOperationException">A channel is encrypted and <paramref name="encrypter"/> is null.</exception>
    public static void RequireEncrypter(IReadOnlyList<string> channels, IBroadcastEncrypter? encrypter)
    {
        ArgumentNullException.ThrowIfNull(channels);
        foreach (var channel in channels)
            Channel.RequireExactPrefix(channel);
        if (encrypter is null && channels.FirstOrDefault(Channel.IsEncryptedPrivate) is { } encrypted)
            throw MissingPackage(encrypted);
    }

    private static InvalidOperationException MissingPackage(string channel) =>
        new($"Channel '{channel}' needs the package Larasharp.Broadcasting.Encryption.");
}
