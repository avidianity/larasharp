namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when credentials succeed or a token is issued for a user.</summary>
public sealed record Login(string Guard, string Identifier);
