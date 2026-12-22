namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when authentication, credential verification, or token refresh fails.</summary>
public sealed record Failed(string Guard, string? Identifier, string Reason);
