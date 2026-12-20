using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Authorization;
using Xunit;

namespace Larasharp.Tests.Unit.Authorization;

public sealed class AccessTests
{
    [Fact(DisplayName = "LS-005__authorization")]
    public async Task AuthorizationRequiresAnIdentityGrantAndMatchingResource()
    {
        var policy = new Permissions();
        Assert.Throws<ArgumentNullException>(() => new Access(null!, policy, ["read"]));
        var access = new Access(new Actor("caller"), policy, ["read", "write"]);
        var token = TestContext.Current.CancellationToken;
        await access.DemandAsync("read", "caller", policy, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("write", "caller", policy, token).AsTask());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("read", "other", policy, token).AsTask());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("unknown", "caller", policy, token).AsTask());
    }

    private sealed class Permissions : IGrants, IPolicy<string>
    {
        public bool Allows(AccessActor actor, string resource) => actor.Name == resource;

        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken)
            => ValueTask.FromResult(permission != "write");
    }
}
