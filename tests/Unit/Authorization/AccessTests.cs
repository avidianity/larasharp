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
        await using var services = new ServiceCollection()
            .AddKeyedSingleton<IPolicy<string>>("read", policy)
            .AddKeyedSingleton<IPolicy<string>>("write", policy)
            .BuildServiceProvider();
        Assert.Throws<ArgumentNullException>(() => new Access(null!, policy, services));
        var actor = new Actor("caller");
        Assert.Throws<ArgumentNullException>(() => new Access(actor, null!, services));
        Assert.Throws<ArgumentNullException>(() => new Access(actor, policy, null!));
        var access = new Access(actor, policy, services);
        var token = TestContext.Current.CancellationToken;
        await access.DemandAsync("read", "caller", token);
        var denied = await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("write", "caller", token).AsTask());
        Assert.IsAssignableFrom<UnauthorizedAccessException>(denied);
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("read", "other", token).AsTask());
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("unknown", "caller", token).AsTask());
    }

    [Fact]
    public async Task GrantsCannotSubstituteTheReadPolicyForLockedWrites()
    {
        await using var services = new ServiceCollection()
            .AddKeyedSingleton<IPolicy<string>>("read", new Permissions())
            .AddKeyedSingleton<IPolicy<string>>("write", new LockedPolicy())
            .BuildServiceProvider();
        var access = new Access(new Actor("caller"), new AllGrants(), services);
        var token = TestContext.Current.CancellationToken;
        await access.DemandAsync("read", "caller", token);
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("write", "caller", token).AsTask());
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("read", 123, token).AsTask());
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("unknown", "caller", token).AsTask());
    }

    private sealed class AllGrants : IGrants
    {
        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken)
            => ValueTask.FromResult(true);
    }

    private sealed class LockedPolicy : IPolicy<string>
    {
        public bool Allows(AccessActor actor, string resource) => false;
    }

    private sealed class Permissions : IGrants, IPolicy<string>
    {
        public bool Allows(AccessActor actor, string resource) => actor.Name == resource;

        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken)
            => ValueTask.FromResult(permission != "write");
    }

    [Fact]
    public async Task SystemOperationsRequireBothGrantsAndMatchingResources()
    {
        var policy = new Permissions();
        await using var provider = new ServiceCollection()
            .AddKeyedSingleton<IPolicy<string>>("read", policy)
            .AddKeyedSingleton<IPolicy<string>>("write", policy)
            .BuildServiceProvider();
        var access = new Access(new SystemActor("maintenance"), policy, provider);
        var token = TestContext.Current.CancellationToken;
        await access.DemandAsync("read", "maintenance", token);
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("read", "private", token).AsTask());
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("write", "maintenance", token).AsTask());
    }

    [Fact]
    public async Task RejectsInvalidActorAndDemandArguments()
    {
        Assert.Throws<ArgumentException>(() => new Actor(" "));
        Assert.Throws<ArgumentException>(() => new Actor(""));
        Assert.Throws<ArgumentNullException>(() => new Actor(null!));
        Assert.Throws<ArgumentException>(() => new SystemActor(" "));
        Assert.Throws<ArgumentNullException>(() => new SystemActor(null!));

        await using var services = new ServiceCollection()
            .AddKeyedSingleton<IPolicy<string>>("read", new Permissions())
            .BuildServiceProvider();
        var access = new Access(new Actor("caller"), new AllGrants(), services);
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentException>(() => access.DemandAsync(" ", "caller", token).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() => access.DemandAsync(null!, "caller", token).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(() => access.DemandAsync<string>("read", null!, token).AsTask());
    }

    [Fact]
    public async Task ForwardsCancellationTokenAndSkipsGrantsWithoutRegisteredPolicy()
    {
        var grants = new SpyGrants();
        var policy = new Permissions();
        await using var services = new ServiceCollection()
            .AddKeyedSingleton<IPolicy<string>>("read", policy)
            .BuildServiceProvider();
        var access = new Access(new Actor("caller"), grants, services);
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAsync<AuthorizationException>(() => access.DemandAsync("missing", "caller", source.Token).AsTask());
        Assert.Equal(0, grants.Calls);

        await access.DemandAsync("read", "caller", source.Token);
        Assert.Equal(1, grants.Calls);
        Assert.Equal(source.Token, grants.LastToken);
    }

    private sealed class SpyGrants : IGrants
    {
        internal int Calls { get; private set; }
        internal CancellationToken LastToken { get; private set; }

        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken)
        {
            Calls++;
            LastToken = cancellationToken;
            return ValueTask.FromResult(true);
        }
    }
}
