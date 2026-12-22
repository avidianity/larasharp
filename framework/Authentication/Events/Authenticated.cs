using System.Security.Claims;

namespace Larasharp.Framework.Authentication.Events;

/// <summary>Dispatched when a request is authenticated by a guard.</summary>
public sealed record Authenticated(string Guard, ClaimsPrincipal Principal);
