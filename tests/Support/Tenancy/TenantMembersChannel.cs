using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using System.Security.Claims;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Admits every user, and names a member after the tenant that authorized it.</summary>
internal sealed class TenantMembersChannel(ITenancy tenancy) : IBroadcastChannel
{
    public Task<object?> JoinAsync(ClaimsPrincipal user, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        var id = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return Task.FromResult<object?>(new Dictionary<string, object?> { ["id"] = id, ["name"] = $"{tenancy.Current?.Code} {id}" });
    }
}
