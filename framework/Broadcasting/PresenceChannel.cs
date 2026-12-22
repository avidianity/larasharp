namespace Larasharp.Framework.Broadcasting;

/// <summary>Represents a presence broadcast channel prefixed with <c>presence-</c>.</summary>
public sealed class PresenceChannel(string name) : Channel($"presence-{ValidateBaseName(name)}");
