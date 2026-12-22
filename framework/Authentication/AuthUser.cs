using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Simple concrete authenticatable user record for applications and tests.</summary>
public sealed record AuthUser(
    string AuthIdentifier,
    string? AuthPassword = null,
    IReadOnlyDictionary<string, string>? AuthClaims = null) : IAuthenticatable;
