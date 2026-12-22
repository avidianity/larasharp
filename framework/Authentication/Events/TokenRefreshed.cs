namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when a token pair is refreshed.</summary>
public sealed record TokenRefreshed(string Guard, string? TokenId);
