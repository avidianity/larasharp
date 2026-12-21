using System.Collections.Concurrent;
using System.Security.Claims;

namespace Larasharp.Framework.Testing;

internal sealed class TestAuthStore
{
    private readonly ConcurrentDictionary<string, ClaimsPrincipal> principals = new(StringComparer.Ordinal);

    public string Register(ClaimsPrincipal principal)
    {
        var token = Guid.CreateVersion7().ToString("N");
        principals[token] = principal;
        return token;
    }

    public bool TryGet(string token, out ClaimsPrincipal principal) =>
        principals.TryGetValue(token, out principal!);
}
