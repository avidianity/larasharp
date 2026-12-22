using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

/// <summary>Application encryption settings loaded from <c>APP_KEY</c>, <c>APP_PREVIOUS_KEYS</c>, and <c>APP_CIPHER</c>.</summary>
public sealed record EncryptionOptions
{
    public Secret? Key { get; init; }
    public IReadOnlyList<Secret> PreviousKeys { get; init; } = [];
    public string Cipher { get; init; } = "AES-256-GCM";
}
