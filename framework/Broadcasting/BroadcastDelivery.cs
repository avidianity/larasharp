namespace Larasharp.Framework.Broadcasting;

/// <summary>The data of one event, ready for the wire, and the channels that receive it.</summary>
public sealed class BroadcastDelivery
{
    internal BroadcastDelivery(IReadOnlyList<string> channels, string dataJson, bool isEncrypted = false)
    {
        Channels = channels;
        DataJson = dataJson;
        IsEncrypted = isEncrypted;
    }

    /// <summary>Gets the channels that receive the same data.</summary>
    public IReadOnlyList<string> Channels { get; }

    /// <summary>Gets the JSON data to send unchanged. On an encrypted channel it is the encrypted form that pusher-js expects.</summary>
    public string DataJson { get; }

    /// <summary>Gets whether <see cref="DataJson"/> is encrypted.</summary>
    public bool IsEncrypted { get; }
}
