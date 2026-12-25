using Larasharp.Framework.Authentication;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Reads which tenant a token names, without any check. Only the cell that gets the request decides whether the token is valid.</summary>
internal static class TokenTenant
{
    internal static Guid? Read(string token) =>
        JwtTokenService.ReadUnverifiedScope(token) is { } scope && Guid.TryParseExact(scope, "D", out var id) ? id : null;
}
