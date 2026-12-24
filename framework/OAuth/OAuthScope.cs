namespace Larasharp.Framework.OAuth;

/// <summary>A permission that a client can request, with the text a user reads on the consent screen.</summary>
public sealed record OAuthScope(string Name, string Description);
