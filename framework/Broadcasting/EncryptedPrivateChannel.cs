namespace Larasharp.Framework.Broadcasting;

/// <summary>Represents an end-to-end encrypted private broadcast channel prefixed with <c>private-encrypted-</c>.</summary>
public sealed class EncryptedPrivateChannel(string name) : Channel($"private-encrypted-{ValidateBaseName(name)}");
