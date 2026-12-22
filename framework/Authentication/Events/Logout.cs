namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when a session or token is logged out via revocation.</summary>
public sealed record Logout(string Guard, string? TokenId);
