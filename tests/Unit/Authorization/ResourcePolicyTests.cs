using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Authorization;

public sealed class ResourcePolicyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ScopedPoliciesAbilitiesAndHooksResolveScopedDependenciesUnderValidateScopes()
    {
        var services = new ServiceCollection()
            .AddScoped<ScopedTenant>()
            .AddGateAbility<ScopedAbility>("tenant-action")
            .AddPolicy<ScopedDoc, ScopedSyncPolicy>("sync-read")
            .AddAsyncPolicy<ScopedDoc, ScopedAsyncPolicy>("async-read")
            .AddResourcePolicy<ScopedDoc, ScopedResourcePolicy>()
            .AddGateHook<ScopedAuditHook>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var lifetime = services.ConfigureAwait(false);

        using var scope = services.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<ScopedTenant>();
        tenant.Id = "t-42";
        var gate = new Gate(new Actor("alice"), scope.ServiceProvider);
        var doc = new ScopedDoc("t-42");

        Assert.True(await gate.AllowsAsync("tenant-action", Token));
        Assert.True(await gate.AllowsAsync("sync-read", doc, Token));
        Assert.True(await gate.AllowsAsync("async-read", doc, Token));
        Assert.True(await gate.AllowsAsync("update", doc, Token));
        Assert.Contains("tenant-action", tenant.Events);
        Assert.Contains("update", tenant.Events);
    }

    [Fact]
    public async Task GuestsAreDeniedByDefaultUnlessExplicitlyAllowed()
    {
        var services = new ServiceCollection();
        new AuthorizationServiceProvider().Register(services);
        services
            .AddGateAbility("auth-only", (_, _) => ValueTask.FromResult(AuthorizationResponse.Allow()))
            .AddGateAbility("public-feed", (actor, _) => ValueTask.FromResult(
                actor.IsGuest ? AuthorizationResponse.Allow("guest ok") : AuthorizationResponse.Allow()), allowGuests: true)
            .AddPolicy<Article>("read-private", (_, _) => true)
            .AddPolicy<Article>("read-public", (_, article) => article.Published, allowGuests: true)
            .AddAsyncPolicy<Article>("preview", (_, article, _) => ValueTask.FromResult(
                article.Published ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny()), allowGuests: true)
            .AddResourcePolicy<PublicBoard, GuestBoardPolicy>();

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var lifetime = provider.ConfigureAwait(false);

        using var scope = provider.CreateScope();
        var guestGate = scope.ServiceProvider.GetRequiredService<IGate>();
        Assert.True(guestGate.Actor.IsGuest);
        Assert.Same(GuestActor.Instance, guestGate.Actor);
        Assert.Equal("guest", guestGate.Actor.Name);

        Assert.False(await guestGate.AllowsAsync("auth-only", Token));
        var publicRes = await guestGate.InspectAsync("public-feed", Token);
        Assert.True(publicRes.Allowed);
        Assert.Equal("guest ok", publicRes.Message);

        var published = new Article("alice", Published: true);
        var draft = new Article("alice", Published: false);
        Assert.False(await guestGate.AllowsAsync("read-private", published, Token));
        Assert.True(await guestGate.AllowsAsync("read-public", published, Token));
        Assert.False(await guestGate.AllowsAsync("read-public", draft, Token));
        Assert.True(await guestGate.AllowsAsync("preview", published, Token));
        Assert.True(await guestGate.AllowsAsync("view", new PublicBoard(true), Token));
        Assert.True(await guestGate.AllowsAsync<PublicBoard>("viewAny", Token));

        var authenticated = guestGate.ForActor(new Actor("alice"));
        Assert.False(authenticated.Actor.IsGuest);
        Assert.True(await authenticated.AllowsAsync("auth-only", Token));
        Assert.True(authenticated.ForActor(null).Actor.IsGuest);
    }

    [Fact]
    public async Task ResourcePolicySupportsStandardCrudCustomActionsBeforeHookAndUsePolicyAttribute()
    {
        var services = BuildValidatedProvider(s => s
            .AddScoped<ScopedTenant>()
            .AddResourcePolicy<Article, ArticlePolicy>());
        await using var lifetime = services.ConfigureAwait(false);

        using var scope = services.CreateScope();
        var alice = new Gate(new Actor("alice"), scope.ServiceProvider);
        var bob = new Gate(new Actor("bob"), scope.ServiceProvider);
        var admin = new Gate(new Actor("superadmin"), scope.ServiceProvider);
        var banned = new Gate(new Actor("banned"), scope.ServiceProvider);
        var doc = new Article("alice", Published: false);

        // Class-level checks (viewAny, create) + kebab/snake normalization
        Assert.True(await alice.AllowsAsync<Article>("viewAny", Token));
        Assert.True(await alice.AllowsAsync<Article>("view-any", Token));
        Assert.True(await alice.AllowsAsync<Article>("view_any", Token));
        Assert.True(await alice.AllowsAsync<Article>("create", Token));
        Assert.False(await bob.AllowsAsync<Article>("create", Token));
        Assert.True(await bob.DeniesAsync<Article>("create", Token));
        Assert.True((await alice.AuthorizeAsync<Article>("create", Token)).Allowed);
        await Assert.ThrowsAsync<AuthorizationException>(() => bob.AuthorizeAsync<Article>("create", Token).AsTask());

        // Instance CRUD + custom ability
        Assert.True(await alice.AllowsAsync("view", doc, Token));
        Assert.True(await alice.AllowsAsync("update", doc, Token));
        Assert.True(await alice.AllowsAsync("delete", doc, Token));
        Assert.True(await alice.AllowsAsync("restore", doc, Token));
        Assert.True(await alice.AllowsAsync("forceDelete", doc, Token));
        Assert.True(await alice.AllowsAsync("force-delete", doc, Token));
        Assert.True(await alice.AllowsAsync("force_delete", doc, Token));
        Assert.True(await alice.AllowsAsync("publish", doc, Token));
        Assert.False(await bob.AllowsAsync("publish", doc, Token));
        Assert.True(await alice.AllowsAsync<Article>("archiveAll", Token));
        Assert.False(await bob.AllowsAsync<Article>("archiveAll", Token));
        Assert.False(await alice.AllowsAsync<Article>("view", Token));

        var missing = await bob.InspectAsync("view", doc, Token);
        Assert.Equal(404, missing.Status);

        // Policy-level BeforeAsync bypass and hard denial
        Assert.True(await admin.AllowsAsync("delete", doc, Token));
        Assert.True(await admin.AllowsAsync<Article>("create", Token));
        var bannedResp = await banned.InspectAsync("view", doc, Token);
        Assert.Equal(423, bannedResp.Status);

        // Class-level combinators
        Assert.True(await alice.AnyAsync<Article>(["unknown", "create"], Token));
        Assert.False(await bob.AnyAsync<Article>(["unknown", "create"], Token));
        Assert.True(await bob.NoneAsync<Article>(["unknown", "create"], Token));
        Assert.False(await alice.NoneAsync<Article>(["unknown", "create"], Token));
        Assert.True(await alice.CheckAsync<Article>(["viewAny", "create"], Token));
        Assert.False(await alice.CheckAsync<Article>(["viewAny", "unknown"], Token));

        // [UsePolicy] automatic discovery with DI injection + invalid attribute guard + default unoverridden policy methods
        Assert.True(await alice.AllowsAsync<AttributedItem>("viewAny", Token));
        Assert.True(await alice.AllowsAsync("view", new AttributedItem("alice"), Token));
        Assert.False(await bob.AllowsAsync("view", new AttributedItem("alice"), Token));
        Assert.False(await alice.AllowsAsync("unhandled", new AttributedItem("alice"), Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => alice.AllowsAsync<BrokenAttributedItem>("viewAny", Token).AsTask());

        var barePolicy = new BareResourcePolicy();
        var item = new PublicBoard(true);
        string[] standardActions = ["viewAny", "create", "view", "update", "delete", "restore", "forceDelete", "custom"];
        foreach (var action in standardActions)
            Assert.Null(await barePolicy.AuthorizeAsync(new Actor("alice"), action, item, Token));
    }

    [Fact]
    public async Task CheckInlineAllowIfDenyIfDefaultDenialAndIntrospectionWork()
    {
        var hookCalls = 0;
        var services = new ServiceCollection()
            .ConfigureAuthorization(o => o.DefaultDenialResponse = AuthorizationResponse.DenyAsNotFound("hidden", "not_found"))
            .ConfigureAuthorization(o => Assert.Equal(404, o.DefaultDenialResponse.Status))
            .AddGateBefore((_, _, _, _) =>
            {
                hookCalls++;
                return ValueTask.FromResult<AuthorizationResponse?>(null);
            })
            .AddGateAbility("a", (_, _) => ValueTask.FromResult(AuthorizationResponse.Allow()))
            .AddGateAbility("b", (_, _) => ValueTask.FromResult(AuthorizationResponse.Allow()))
            .AddPolicy<Article>("read", (actor, doc) => actor.Name == doc.Owner)
            .AddAsyncPolicy<Article>("edit", (actor, doc, _) => ValueTask.FromResult(
                actor.Name == doc.Owner ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny("no edit")))
            .BuildServiceProvider();
        await using var lifetime = services.ConfigureAwait(false);

        var gate = new Gate(new Actor("alice"), services);
        var own = new Article("alice", true);
        var foreign = new Article("bob", false);

        // CheckAsync (all abilities)
        Assert.True(await gate.CheckAsync(["a", "b"], Token));
        Assert.False(await gate.CheckAsync(["a", "missing"], Token));
        Assert.True(await gate.CheckAsync([], Token));
        Assert.True(await gate.CheckAsync(["read", "edit"], own, Token));
        Assert.False(await gate.CheckAsync(["read", "edit"], foreign, Token));

        // DefaultDenialResponse applies to missing abilities, sync false policies, and missing resource policies
        var unknownAbility = await gate.InspectAsync("missing", Token);
        Assert.Equal(404, unknownAbility.Status);
        Assert.Equal("not_found", unknownAbility.Code);

        var syncDenied = await gate.InspectAsync("read", foreign, Token);
        Assert.Equal(404, syncDenied.Status);

        var missingResource = await gate.InspectAsync<PublicBoard>("viewAny", Token);
        Assert.Equal(404, missingResource.Status);

        // Inline AllowIf / DenyIf bypass global hooks
        var hooksBeforeInline = hookCalls;
        Assert.True(gate.AllowIf(true).Allowed);
        Assert.True(gate.DenyIf(false).Allowed);
        Assert.True((await gate.AllowIfAsync((actor, _) => ValueTask.FromResult(actor.Name == "alice"), cancellationToken: Token)).Allowed);
        Assert.True((await gate.DenyIfAsync((actor, _) => ValueTask.FromResult(actor.Name == "bob"), cancellationToken: Token)).Allowed);

        var inlineDefault = Assert.Throws<AuthorizationException>(() => gate.AllowIf(false));
        Assert.Equal(404, inlineDefault.Response.Status);

        var inlineCustom = Assert.Throws<AuthorizationException>(() => gate.DenyIf(true, "Suspended", "suspended", 423));
        Assert.Equal(423, inlineCustom.Response.Status);
        Assert.Equal("Suspended", inlineCustom.Response.Message);

        var asyncInline = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gate.AllowIfAsync((_, _) => ValueTask.FromResult(false), "No access", cancellationToken: Token).AsTask());
        Assert.Equal("No access", asyncInline.Response.Message);

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            gate.DenyIfAsync((_, _) => ValueTask.FromResult(true), cancellationToken: Token).AsTask());
        Assert.Equal(hooksBeforeInline, hookCalls);

        // HasAbility / HasPolicy introspection
        Assert.True(gate.HasAbility("a"));
        Assert.False(gate.HasAbility("missing"));
        Assert.True(gate.HasPolicy<Article>("read"));
        Assert.True(gate.HasPolicy<Article>("edit"));
        Assert.False(gate.HasPolicy<Article>());
        Assert.True(gate.HasPolicy<AttributedItem>());
        Assert.False(gate.HasPolicy<PublicBoard>("read"));

        // Options guard
        var options = new AuthorizationOptions();
        Assert.Throws<ArgumentException>(() => options.DefaultDenialResponse = AuthorizationResponse.Allow());
        Assert.Throws<ArgumentNullException>(() => options.DefaultDenialResponse = null!);
    }

    [Fact]
    public async Task UsePolicyDisposesActivatedDisposablePoliciesWithoutDisposingDiManagedOnes()
    {
        var tracker = new DisposalTracker();
        var services = new ServiceCollection()
            .AddSingleton(tracker)
            .AddScoped<DiManagedDisposablePolicy>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var lifetime = services.ConfigureAwait(false);

        using (var scope = services.CreateScope())
        {
            var gate = new Gate(new Actor("alice"), scope.ServiceProvider);
            Assert.True(await gate.AllowsAsync<SyncDisposableAttributedItem>("viewAny", Token));
            Assert.Equal(1, tracker.SyncDisposed);

            Assert.True(await gate.AllowsAsync<AsyncDisposableAttributedItem>("viewAny", Token));
            Assert.Equal(1, tracker.AsyncDisposed);

            Assert.True(await gate.AllowsAsync<DiManagedAttributedItem>("viewAny", Token));
            Assert.Equal(0, tracker.DiManagedDisposed);
        }

        Assert.Equal(1, tracker.DiManagedDisposed);
    }

    [Fact]
    public async Task TypeLevelGateChecksNeverInvokeInstancePolicyMethodsForStructResources()
    {
        var tracker = new StructPolicyTracker();
        var directTracker = new DirectStructPolicyTracker();
        var services = BuildValidatedProvider(s => s
            .AddSingleton(tracker)
            .AddSingleton(directTracker)
            .AddResourcePolicy<DirectStructItem, DirectStructPolicy>());
        await using var lifetime = services.ConfigureAwait(false);

        using var scope = services.CreateScope();
        var alice = new Gate(new Actor("alice"), scope.ServiceProvider);
        var bob = new Gate(new Actor("bob"), scope.ServiceProvider);

        Assert.True(await alice.AllowsAsync<AttributedStructItem>("viewAny", Token));
        Assert.True(await alice.AllowsAsync<AttributedStructItem>("create", Token));

        string[] instanceAbilities = ["view", "update", "delete", "restore", "forceDelete"];
        foreach (var ability in instanceAbilities)
            Assert.False(await alice.AllowsAsync<AttributedStructItem>(ability, Token));
        Assert.False(await alice.AllowsAsync<AttributedStructItem>("publish", Token));
        Assert.Equal(0, tracker.InstanceCalls);
        Assert.Equal(0, tracker.CustomCalls);

        var owned = new AttributedStructItem("alice");
        foreach (var ability in instanceAbilities)
        {
            Assert.True(await alice.AllowsAsync(ability, owned, Token));
            Assert.False(await bob.AllowsAsync(ability, owned, Token));
        }

        Assert.True(await alice.AllowsAsync("publish", owned, Token));
        Assert.False(await bob.AllowsAsync("publish", owned, Token));
        Assert.Equal(instanceAbilities.Length * 2, tracker.InstanceCalls);
        Assert.Equal(2, tracker.CustomCalls);

        // Direct IResourcePolicy<T> on a struct must not be invoked with default(T) on type-level checks.
        Assert.False(await alice.AllowsAsync<DirectStructItem>("update", Token));
        Assert.False(await alice.AllowsAsync<DirectStructItem>("viewAny", Token));
        Assert.Equal(0, directTracker.AuthorizeCalls);

        var directOwned = new DirectStructItem("alice");
        Assert.True(await alice.AllowsAsync("update", directOwned, Token));
        Assert.False(await bob.AllowsAsync("update", directOwned, Token));
        Assert.Equal(2, directTracker.AuthorizeCalls);
    }

    private static ServiceProvider BuildValidatedProvider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedTenant
    {
        public string Id { get; set; } = string.Empty;
        public List<string> Events { get; } = [];
    }

    private sealed record ScopedDoc(string TenantId);

    private sealed record Article(string Owner, bool Published);

    private sealed record PublicBoard(bool Open);

    [UsePolicy(typeof(AttributedItemPolicy))]
    private sealed record AttributedItem(string Owner);

    [UsePolicy(typeof(string))]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Used as generic type argument.")]
    private sealed record BrokenAttributedItem;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedAbility(ScopedTenant tenant) : IGateAbility
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(tenant.Id == "t-42" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny());
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedSyncPolicy(ScopedTenant tenant) : IPolicy<ScopedDoc>
    {
        public bool Allows(AccessActor actor, ScopedDoc resource) => resource.TenantId == tenant.Id;
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedAsyncPolicy(ScopedTenant tenant) : IAsyncPolicy<ScopedDoc>
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, ScopedDoc resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(resource.TenantId == tenant.Id ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny());
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedResourcePolicy(ScopedTenant tenant) : ResourcePolicy<ScopedDoc>
    {
        public override ValueTask<AuthorizationResponse?> UpdateAsync(AccessActor actor, ScopedDoc resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(resource.TenantId == tenant.Id ? Allow() : Deny());
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ScopedAuditHook(ScopedTenant tenant) : IGateHook
    {
        public ValueTask<AuthorizationResponse?> AfterAsync(
            AccessActor actor,
            string ability,
            object? resource,
            AuthorizationResponse response,
            CancellationToken cancellationToken = default)
        {
            tenant.Events.Add(ability);
            return ValueTask.FromResult<AuthorizationResponse?>(null);
        }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class GuestBoardPolicy : ResourcePolicy<PublicBoard>
    {
        public override bool AllowsGuests => true;

        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public override ValueTask<AuthorizationResponse?> ViewAsync(AccessActor actor, PublicBoard resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(resource.Open ? Allow() : Deny());
    }

    private abstract class OwnerCrudPolicy<T> : ResourcePolicy<T>
        where T : notnull
    {
        protected abstract ValueTask<AuthorizationResponse?> AuthorizeOwnerAsync(AccessActor actor, T resource);

        public override ValueTask<AuthorizationResponse?> UpdateAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
            AuthorizeOwnerAsync(actor, resource);

        public override ValueTask<AuthorizationResponse?> DeleteAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
            AuthorizeOwnerAsync(actor, resource);

        public override ValueTask<AuthorizationResponse?> RestoreAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
            AuthorizeOwnerAsync(actor, resource);

        public override ValueTask<AuthorizationResponse?> ForceDeleteAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
            AuthorizeOwnerAsync(actor, resource);
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ArticlePolicy : OwnerCrudPolicy<Article>
    {
        public override ValueTask<AuthorizationResponse?> BeforeAsync(AccessActor actor, string ability, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name switch
            {
                "superadmin" => Allow("superadmin"),
                "banned" => DenyWithStatus(423, "banned"),
                _ => null,
            });

        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public override ValueTask<AuthorizationResponse?> CreateAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == "alice" ? Allow() : Deny("writers only"));

        public override ValueTask<AuthorizationResponse?> ViewAsync(AccessActor actor, Article resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == resource.Owner ? Allow() : DenyAsNotFound());

        protected override ValueTask<AuthorizationResponse?> AuthorizeOwnerAsync(AccessActor actor, Article resource) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == resource.Owner ? Allow() : Deny());

        protected override ValueTask<AuthorizationResponse?> AuthorizeCustomAsync(
            AccessActor actor,
            string ability,
            Article? resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(
                ability == "publish" && resource is not null && actor.Name == resource.Owner
                    || ability == "archiveAll" && resource is null && actor.Name == "alice"
                    ? Allow()
                    : null);
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via ActivatorUtilities.")]
    private sealed class AttributedItemPolicy(ScopedTenant tenant) : ResourcePolicy<AttributedItem>
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(tenant is not null ? Allow() : Deny());

        public override ValueTask<AuthorizationResponse?> ViewAsync(AccessActor actor, AttributedItem resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == resource.Owner ? Allow() : Deny());
    }

    private sealed class BareResourcePolicy : ResourcePolicy<PublicBoard>;

    private sealed class DisposalTracker
    {
        public int SyncDisposed { get; set; }
        public int AsyncDisposed { get; set; }
        public int DiManagedDisposed { get; set; }
    }

    [UsePolicy(typeof(SyncDisposablePolicy))]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Used as generic type argument.")]
    private sealed record SyncDisposableAttributedItem;

    [UsePolicy(typeof(AsyncDisposablePolicy))]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Used as generic type argument.")]
    private sealed record AsyncDisposableAttributedItem;

    [UsePolicy(typeof(DiManagedDisposablePolicy))]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Used as generic type argument.")]
    private sealed record DiManagedAttributedItem;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via ActivatorUtilities.")]
    private sealed class SyncDisposablePolicy(DisposalTracker tracker) : ResourcePolicy<SyncDisposableAttributedItem>, IDisposable
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public void Dispose() => tracker.SyncDisposed++;
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via ActivatorUtilities.")]
    private sealed class AsyncDisposablePolicy(DisposalTracker tracker) : ResourcePolicy<AsyncDisposableAttributedItem>, IAsyncDisposable
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public ValueTask DisposeAsync()
        {
            tracker.AsyncDisposed++;
            return ValueTask.CompletedTask;
        }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class DiManagedDisposablePolicy(DisposalTracker tracker) : ResourcePolicy<DiManagedAttributedItem>, IDisposable
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public void Dispose() => tracker.DiManagedDisposed++;
    }

    private sealed class StructPolicyTracker
    {
        public int InstanceCalls { get; set; }
        public int CustomCalls { get; set; }
    }

    [UsePolicy(typeof(AttributedStructItemPolicy))]
    private readonly record struct AttributedStructItem(string Owner);

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via ActivatorUtilities.")]
    private sealed class AttributedStructItemPolicy(StructPolicyTracker tracker) : OwnerCrudPolicy<AttributedStructItem>
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public override ValueTask<AuthorizationResponse?> CreateAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(Allow());

        public override ValueTask<AuthorizationResponse?> ViewAsync(AccessActor actor, AttributedStructItem resource, CancellationToken cancellationToken = default) =>
            AuthorizeOwnerAsync(actor, resource);

        protected override ValueTask<AuthorizationResponse?> AuthorizeOwnerAsync(AccessActor actor, AttributedStructItem resource)
        {
            tracker.InstanceCalls++;
            return ValueTask.FromResult<AuthorizationResponse?>(resource.Owner is null || actor.Name == resource.Owner ? Allow() : Deny());
        }

        protected override ValueTask<AuthorizationResponse?> AuthorizeCustomAsync(
            AccessActor actor,
            string ability,
            AttributedStructItem resource,
            CancellationToken cancellationToken = default)
        {
            tracker.CustomCalls++;
            return ValueTask.FromResult<AuthorizationResponse?>(
                ability == "publish" && (resource.Owner is null || actor.Name == resource.Owner) ? Allow() : null);
        }
    }

    private sealed class DirectStructPolicyTracker
    {
        public int AuthorizeCalls { get; set; }
    }

    private readonly record struct DirectStructItem(string Owner);

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class DirectStructPolicy(DirectStructPolicyTracker tracker) : IResourcePolicy<DirectStructItem>
    {
        public ValueTask<AuthorizationResponse?> AuthorizeAsync(
            AccessActor actor,
            string ability,
            DirectStructItem resource,
            CancellationToken cancellationToken = default)
        {
            tracker.AuthorizeCalls++;
            return ValueTask.FromResult<AuthorizationResponse?>(
                ability == "update" && actor.Name == resource.Owner
                    ? AuthorizationResponse.Allow()
                    : AuthorizationResponse.Deny());
        }
    }
}
