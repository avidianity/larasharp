using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Unit.Authorization;

public sealed class GateTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EvaluatesAbilitiesSyncAndAsyncPoliciesResponsesAndCombinators()
    {
        var services = new ServiceCollection()
            .AddGateAbility("view-dashboard", (actor, _) => ValueTask.FromResult(
                actor.Name == "alice" ? AuthorizationResponse.Allow("welcome", "ok") : AuthorizationResponse.Deny("no dashboard", "no_dash")))
            .AddGateAbility<ExportAbility>("export")
            .AddPolicy<Document, ReadDocumentPolicy>("read")
            .AddPolicy<Document>("edit", (actor, doc) => actor.Name == doc.Owner)
            .AddAsyncPolicy<Document, DeleteDocumentPolicy>("delete")
            .AddAsyncPolicy<Document>("archive", (actor, doc, _) => ValueTask.FromResult(
                actor.Name == doc.Owner
                    ? AuthorizationResponse.Allow()
                    : AuthorizationResponse.DenyAsNotFound("missing", "hidden")))
            .BuildServiceProvider();
        await using var lifetime = services.ConfigureAwait(true);

        var gate = new Gate(new Actor("alice"), services);
        var own = new Document("alice");
        var foreign = new Document("bob");

        Assert.True(await gate.AllowsAsync("view-dashboard", Token).ConfigureAwait(true));
        Assert.False(await gate.DeniesAsync("view-dashboard", Token).ConfigureAwait(true));
        Assert.True(await gate.DeniesAsync("unknown", Token).ConfigureAwait(true));
        Assert.False(await gate.AllowsAsync("export", Token).ConfigureAwait(true));

        Assert.True(await gate.AllowsAsync("read", own, Token).ConfigureAwait(true));
        Assert.True(await gate.AllowsAsync("edit", own, Token).ConfigureAwait(true));
        Assert.True(await gate.DeniesAsync("edit", foreign, Token).ConfigureAwait(true));
        Assert.True(await gate.AllowsAsync("delete", own, Token).ConfigureAwait(true));
        Assert.True(await gate.AllowsAsync("archive", own, Token).ConfigureAwait(true));

        var hidden = await gate.InspectAsync("archive", foreign, Token).ConfigureAwait(true);
        Assert.True(hidden.Denied);
        Assert.Equal(404, hidden.Status);
        Assert.Equal("hidden", hidden.Code);
        Assert.Equal("missing", hidden.Message);

        var notFoundError = await Assert.ThrowsAsync<AuthorizationException>(() =>
            gate.AuthorizeAsync("archive", foreign, Token).AsTask()).ConfigureAwait(true);
        Assert.Equal(404, notFoundError.Response.Status);
        Assert.True(Access.IsDenial(notFoundError));

        Assert.True(await gate.AnyAsync(["unknown", "view-dashboard"], Token).ConfigureAwait(true));
        Assert.False(await gate.AnyAsync(["unknown", "export"], Token).ConfigureAwait(true));
        Assert.True(await gate.NoneAsync(["unknown", "export"], Token).ConfigureAwait(true));
        Assert.False(await gate.NoneAsync(["unknown", "view-dashboard"], Token).ConfigureAwait(true));

        Assert.True(await gate.AnyAsync(["edit", "delete"], own, Token).ConfigureAwait(true));
        Assert.False(await gate.AnyAsync(["edit", "delete"], foreign, Token).ConfigureAwait(true));
        Assert.True(await gate.NoneAsync(["edit", "delete"], foreign, Token).ConfigureAwait(true));
        Assert.False(await gate.NoneAsync(["edit", "delete"], own, Token).ConfigureAwait(true));

        var approved = await gate.AuthorizeAsync("view-dashboard", Token).ConfigureAwait(true);
        Assert.True(approved.Allowed);
        Assert.Equal("welcome", approved.Message);

        var bobGate = gate.ForActor(new Actor("bob"));
        Assert.True(await bobGate.DeniesAsync("view-dashboard", Token).ConfigureAwait(true));
        Assert.True(await bobGate.AllowsAsync("edit", foreign, Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task ExecutesBeforeAndAfterHooksAndOptionalGrants()
    {
        var audit = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton<IGrants>(new PrefixGrants("allow:"))
            .AddGateAbility("allow:view", (_, _) => ValueTask.FromResult(AuthorizationResponse.Allow()))
            .AddGateAbility("blocked:view", (_, _) => ValueTask.FromResult(AuthorizationResponse.Allow()))
            .AddGateHook<PassthroughHook>()
            .AddGateBefore((actor, ability, _, _) => ValueTask.FromResult<AuthorizationResponse?>(
                actor.Name == "superadmin" ? AuthorizationResponse.Allow("bypass") : null))
            .AddGateAfter((actor, ability, _, response, _) =>
            {
                audit.Add($"{actor.Name}:{ability}:{response.Allowed}");
                return ValueTask.FromResult<AuthorizationResponse?>(
                    ability == "allow:view" && actor.Name == "suspended"
                        ? AuthorizationResponse.DenyWithStatus(423, "locked")
                        : null);
            })
            .BuildServiceProvider();
        await using var lifetime = services.ConfigureAwait(true);

        var adminGate = new Gate(new Actor("superadmin"), services);
        Assert.True(await adminGate.AllowsAsync("blocked:view", Token).ConfigureAwait(true));

        var userGate = new Gate(new Actor("alice"), services);
        Assert.True(await userGate.AllowsAsync("allow:view", Token).ConfigureAwait(true));
        Assert.False(await userGate.AllowsAsync("blocked:view", Token).ConfigureAwait(true));

        var suspendedGate = new Gate(new Actor("suspended"), services);
        var locked = await suspendedGate.InspectAsync("allow:view", Token).ConfigureAwait(true);
        Assert.True(locked.Denied);
        Assert.Equal(423, locked.Status);
        Assert.Equal(["superadmin:blocked:view:True", "alice:allow:view:True", "alice:blocked:view:False", "suspended:allow:view:True"], audit);

        var access = new Access(new Actor("alice"), new PrefixGrants("allow:"), services);
        Assert.False(await access.AllowsAsync("allow:view", "doc", Token).ConfigureAwait(true));
        Assert.True((await access.InspectAsync("allow:view", "doc", Token).ConfigureAwait(true)).Denied);
    }

    [Fact]
    public void TranslatesAuthorizationResponsesAndValidatesErrorStatusBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AuthorizationResponse.DenyWithStatus(200));
        Assert.Throws<ArgumentOutOfRangeException>(() => AuthorizationResponse.DenyWithStatus(600));
        Assert.Equal(404, AuthorizationResponse.DenyAsNotFound().Status);

        var defaultEx = new AuthorizationException();
        var msgEx = new AuthorizationException("denied");
        var innerEx = new AuthorizationException("wrapped", new InvalidOperationException());
        Assert.True(typeof(AuthorizationException).IsDefined(typeof(Larasharp.Framework.Foundation.DontReportAttribute), inherit: false));
        Assert.True(Access.IsDenial(defaultEx));
        Assert.Equal("denied", msgEx.Response.Message);
        Assert.NotNull(innerEx.InnerException);

        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        var forbidden = ErrorTranslation.Translate(new AuthorizationException(AuthorizationResponse.Deny()), messages);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.Status);

        var notFound = ErrorTranslation.Translate(new AuthorizationException(AuthorizationResponse.DenyAsNotFound()), messages);
        Assert.Equal(StatusCodes.Status404NotFound, notFound.Status);

        var gone = ErrorTranslation.Translate(new AuthorizationException(AuthorizationResponse.DenyWithStatus(410)), messages);
        Assert.Equal(StatusCodes.Status410Gone, gone.Status);

        Assert.Empty(typeof(AuthorizationResponse).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Throws<ArgumentException>(() => new AuthorizationException(AuthorizationResponse.Allow()));

        var custom = ErrorTranslation.Translate(
            new AuthorizationException(AuthorizationResponse.DenyWithStatus(402, "Upgrade plan.", "payment_required")),
            messages);
        Assert.Equal(402, custom.Status);
        Assert.Equal("payment_required", custom.Code);
        Assert.Equal("Upgrade plan.", custom.UserMessage);
    }

    [Fact]
    public async Task AuthorizationServiceProviderRegistersScopedGate()
    {
        var services = new ServiceCollection();
        new AuthorizationServiceProvider().Register(services);
        services.AddScoped<AccessActor>(_ => new Actor("alice"));
        services.AddGateAbility("edit-billing", (actor, _) => ValueTask.FromResult(
            actor.Name == "alice" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny()));
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);

        using var scope = provider.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IGate>();
        Assert.True(await gate.AllowsAsync("edit-billing", Token).ConfigureAwait(true));

        AccessActor? dynamicActor = null;
        var dynamicGate = new Gate(() => dynamicActor, scope.ServiceProvider);
        Assert.Same(GuestActor.Instance, dynamicGate.Actor);
        Assert.False(await dynamicGate.AllowsAsync("edit-billing", Token).ConfigureAwait(true));

        dynamicActor = new Actor("alice");
        Assert.Equal("alice", dynamicGate.Actor.Name);
        Assert.True(await dynamicGate.AllowsAsync("edit-billing", Token).ConfigureAwait(true));

        var fixedGate = dynamicGate.ForActor(new Actor("bob"));
        Assert.False(await fixedGate.AllowsAsync("edit-billing", Token).ConfigureAwait(true));
    }

    private sealed record Document(string Owner);

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ExportAbility : IGateAbility
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(actor.Name == "exporter" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny());
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class ReadDocumentPolicy : IPolicy<Document>
    {
        public bool Allows(AccessActor actor, Document resource) => actor.Name == resource.Owner;
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class DeleteDocumentPolicy : IAsyncPolicy<Document>
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, Document resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(actor.Name == resource.Owner ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny());
    }

    private sealed class PrefixGrants(string prefix) : IGrants
    {
        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken) =>
            ValueTask.FromResult(permission.StartsWith(prefix, StringComparison.Ordinal));
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class PassthroughHook : IGateHook;
}
