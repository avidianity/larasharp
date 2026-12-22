namespace Larasharp.Framework.Broadcasting;

/// <summary>Represents a private broadcast channel prefixed with <c>private-</c>.</summary>
public sealed class PrivateChannel(string name) : Channel($"private-{ValidateBaseName(name)}");
