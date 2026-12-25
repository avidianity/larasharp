namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Encrypts event payloads for <c>private-encrypted-*</c> channels.</summary>
public interface IBroadcastEncrypter
{
    /// <summary>Returns the encrypted form of a JSON payload that the subscribers of <paramref name="channelName"/> can read.</summary>
    string Encrypt(string channelName, string payloadJson);
}
