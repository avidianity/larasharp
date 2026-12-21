using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Http.Authorization;
using Larasharp.Tests.Support.Http;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class AuthorizationHttpTests
{
    [Fact]
    public async Task CanAttributeAndControllerAuthorizeEnforceAbilitiesPoliciesAndGuestDenial()
    {
        var currentActor = new ActorHolder();
        var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(AuthorizationEndpointController))(services);
                services.AddScoped<AccessActor>(_ => currentActor.Current ?? GuestActor.Instance);
                services.AddGateAbility("view-reports", (actor, _) => ValueTask.FromResult(
                    actor.Name == "alice" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny("Reports restricted.")));
                services.AddResourcePolicy<AuthorizationEndpointController.InvoiceResource, InvoicePolicy>();
            },
        });
        await using var lifetime = app.ConfigureAwait(false);
        using var client = await app.StartClientAsync();

        // Anonymous guest is auto-denied with 403
        currentActor.Current = null;
        using var guestReports = await client.GetAsync(Path("/v1/auth-test/reports"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, guestReports.StatusCode);

        // Authenticated non-admin denied with 403 on ability and 404 on resource policy
        currentActor.Current = new Actor("bob");
        using var bobReports = await client.GetAsync(Path("/v1/auth-test/reports"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, bobReports.StatusCode);

        using var bobCreate = await client.PostAsync(Path("/v1/auth-test/invoices"), null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, bobCreate.StatusCode);

        using var bobReadForeign = await client.GetAsync(Path("/v1/auth-test/invoices/alice"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, bobReadForeign.StatusCode);

        using var bobReadOwn = await client.GetAsync(Path("/v1/auth-test/invoices/bob"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, bobReadOwn.StatusCode);

        // Authorized actor passes [Can("ability")], [Can("create", typeof(...))], and controller AuthorizeAsync
        currentActor.Current = new Actor("alice");
        using var aliceReports = await client.GetAsync(Path("/v1/auth-test/reports"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, aliceReports.StatusCode);

        using var aliceCreate = await client.PostAsync(Path("/v1/auth-test/invoices"), null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, aliceCreate.StatusCode);

        using var aliceInline = await client.GetAsync(Path("/v1/auth-test/inline"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, aliceInline.StatusCode);

        Assert.Throws<ArgumentException>(() => new CanAttribute(" "));
        Assert.Throws<ArgumentNullException>(() => new CanAttribute("create", null!));
    }

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private sealed class ActorHolder
    {
        public AccessActor? Current { get; set; }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by DI.")]
    private sealed class InvoicePolicy : ResourcePolicy<AuthorizationEndpointController.InvoiceResource>
    {
        public override ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == "alice" ? Allow() : Deny());

        public override ValueTask<AuthorizationResponse?> CreateAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == "alice" ? Allow() : Deny());

        public override ValueTask<AuthorizationResponse?> ViewAsync(
            AccessActor actor,
            AuthorizationEndpointController.InvoiceResource resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AuthorizationResponse?>(actor.Name == resource.Owner ? Allow() : DenyAsNotFound());
    }
}
