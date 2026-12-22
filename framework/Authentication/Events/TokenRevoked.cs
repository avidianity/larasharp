namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when a token identifier is revoked.</summary>
public sealed record TokenRevoked(string Guard, string TokenId);
