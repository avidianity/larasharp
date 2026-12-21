using FluentValidation;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class HttpTestingHarnessTests
{
    private static readonly int[] OneTwo = [1, 2];
    private static readonly int[] OneOnly = [1];
    private static readonly int[] OneThree = [1, 3];

    private static CancellationToken Token => TestApi.Cancellation;

    [Fact]
    public async Task FluentClientSupportsCrudValidationIdempotencyHeadersAndToon()
    {
        await using var app = CreateApp();
        var client = await app.StartTestClientAsync(Token);

        var created = await client
            .WithIdempotencyKey("harness-create-1")
            .PostJsonAsync("/v1/test-widgets", new CreateWidget("Bolt", 4, null, null, null, "ABC", "steel"), Token);

        created
            .AssertCreated()
            .AssertSuccessful()
            .AssertJson()
            .AssertContentType(MediaTypes.Json)
            .AssertHeader("X-Content-Type-Options", "nosniff")
            .AssertHeader("Location")
            .AssertHeaderMissing("Idempotent-Replayed")
            .AssertSee("Bolt")
            .AssertDontSee("Unrelated")
            .AssertJson(new { name = "Bolt", quantity = 4 })
            .AssertJsonPath("quantity", 4m)
            .AssertJsonPath<string>("name", name => name == "Bolt")
            .AssertJsonMissingPath("does_not_exist")
            .AssertJsonStructure("id", "name", "quantity");

        var widgetId = created.Json<Widget>()!.Id;
        Assert.Equal(widgetId, created.Data<Widget>()!.Id);
        Assert.NotNull(created.JsonNode());
        Assert.False(created.Bytes.IsEmpty);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var list = await client.GetJsonAsync("/v1/test-widgets", Token);
        list
            .AssertOk()
            .AssertJsonCount(1, "data")
            .AssertJsonPath("data.0.name", "Bolt")
            .AssertJsonStructure("data.*.id", "data.*.name", "meta.per_page");

        var patched = await client.PatchJsonAsync($"/v1/test-widgets/{widgetId}", new Dictionary<string, object?> { ["name"] = "Copper Bolt" }, Token);
        patched.AssertOk().AssertJsonPath("name", "Copper Bolt");

        var deleted = await client.DeleteJsonAsync($"/v1/harness/items/{widgetId}", null, Token);
        deleted.AssertNoContent();

        var invalid = await client.PostJsonAsync("/v1/test-widgets", new CreateWidget("", 0, null, null, null, "bad", "x"), Token);
        invalid
            .AssertUnprocessable()
            .AssertJsonPath("code", "validation_failed")
            .AssertJsonValidationErrors("name", "quantity", "code")
            .AssertJsonValidationErrorFor("name", "required")
            .AssertOnlyJsonValidationErrors("name", "quantity", "code")
            .AssertJsonMissingValidationErrors("notes");

        var toonPayload = new NegotiationProbeController.SamplePayload(
            "Gear",
            NegotiationProbeController.SampleKind.HighPriority,
            [new("G-1", 2), new("G-2", 5)]);

        var toonResponse = await client.PostToonAsync("/v1/negotiation/create", toonPayload, Token);
        toonResponse
            .AssertOk()
            .AssertToon()
            .AssertContentType(MediaTypes.Toon)
            .AssertToon(new { display_name = "Gear", kind = "high_priority" })
            .AssertToonPath("items.1.count", 5)
            .AssertToonCount(2, "items");
        Assert.Equal("Gear", toonResponse.Toon<NegotiationProbeController.SamplePayload>()?.DisplayName);
        Assert.Equal("Gear", toonResponse.Data<NegotiationProbeController.SamplePayload>()?.DisplayName);
        Assert.NotNull(toonResponse.ToonNode());

        var toonGet = await client.GetToonAsync("/v1/negotiation/object", Token);
        toonGet.AssertOk().AssertToon().AssertToonPath("display_name", "alpha");

        var toonPatch = await client.PatchToonAsync("/v1/negotiation/patch", new { display_name = "Trimmed" }, Token);
        toonPatch.AssertOk().AssertToon().AssertToonPath("display_name", "Trimmed");

        var toonInvalid = await client
            .AcceptToon()
            .PostJsonAsync("/v1/test-widgets", new CreateWidget("", 0, null, null, null, "ABC", "steel"), Token);
        toonInvalid
            .AssertUnprocessable()
            .AssertToon()
            .AssertToonValidationErrors("name", "quantity");
    }

    [Fact]
    public async Task ActingAsAuthenticatesConcurrentClientsAndMultipartUploadsWork()
    {
        await using var app = CreateApp();
        var client = await app.StartTestClientAsync(Token);

        var alice = client.ActingAs("alice", roles: ["admin", "editor"], claims: [new Claim("tenant", "acme")]);
        var bob = client.ActingAs("bob");

        var (aliceRes, bobRes, guestRes) = (
            await alice.GetJsonAsync("/v1/harness/whoami", Token),
            await bob.GetJsonAsync("/v1/harness/whoami", Token),
            await alice.AsGuest().GetJsonAsync("/v1/harness/whoami", Token));

        aliceRes
            .AssertOk()
            .AssertJson(new { authenticated = true, user_id = "alice", tenant = "acme" })
            .AssertJsonCount(2, "roles")
            .AssertJsonPath("roles.0", "admin");

        bobRes
            .AssertOk()
            .AssertJson(new { authenticated = true, user_id = "bob" })
            .AssertJsonCount(0, "roles");

        guestRes
            .AssertOk()
            .AssertStatus(HttpStatusCode.OK)
            .AssertJson(new { authenticated = false, user_id = (string?)null })
            .AssertJson(JsonNode.Parse("""{"authenticated":false,"user_id":null}""")!)
            .AssertJsonPath("user_id", null)
            .AssertJsonPath<string?>("user_id", value => value is null);
        Assert.NotEmpty(guestRes.Headers);

        var unknownNonce = await client
            .AcceptJson()
            .WithHeader(TestAuth.HeaderName, "unknown-nonce")
            .GetJsonAsync("/v1/harness/whoami", Token);
        unknownNonce.AssertOk().AssertJsonPath("authenticated", false);

        var withMeta = await client
            .WithToken("secret-tok")
            .WithHeader("X-Custom", "one")
            .WithHeaders([new KeyValuePair<string, string>("X-Custom", "two")])
            .WithQuery("tag", "v1")
            .WithQuery([new KeyValuePair<string, string?>("page", "3")])
            .GetAsync("/v1/harness/whoami", Token);
        withMeta
            .AssertOk()
            .AssertJson(new { authorization = "Bearer secret-tok", custom = "two", query_tag = "v1", query_page = "3" });

        var withBasic = await client
            .WithBasicAuth("user", "pass")
            .WithoutHeader("X-Custom")
            .GetJsonAsync("/v1/harness/whoami", Token);
        withBasic.AssertOk().AssertJsonPath("authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:pass")));

        var upload = await client.PostMultipartAsync("/v1/harness/upload", form =>
        {
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("file-body")), "file", "note.txt");
            form.Add(new StringContent("docs"), "label");
        }, Token);
        upload.AssertCreated().AssertExactJson(new { file_name = "note.txt", label = "docs", content = "file-body" });

        var echoed = await client.PutJsonAsync("/v1/harness/echo", new { a = 1, b = true }, Token);
        echoed.AssertOk().AssertExactJson(new { a = 1, b = true });

        var putToon = await client.PutToonAsync("/v1/harness/echo", new { a = 2 }, Token);
        putToon.AssertOk().AssertToon().AssertToonPath("a", 2);

        var head = await client.HeadAsync("/missing", Token);
        head.AssertNotFound();
    }

    [Fact]
    public async Task StatusAndAssertionFailurePathsThrowDescriptiveTestAssertionExceptions()
    {
        await using var app = CreateApp();
        var client = await app.StartTestClientAsync(Token);

        (await client.GetAsync("/v1/harness/status/202", Token)).AssertAccepted();
        (await client.GetAsync("/v1/harness/status/302", Token)).AssertRedirect().AssertRedirect("/v1/harness/whoami");
        (await client.GetAsync("/v1/harness/status/400", Token)).AssertBadRequest();
        (await client.GetAsync("/v1/harness/status/401", Token)).AssertUnauthorized();
        (await client.GetAsync("/v1/harness/status/403", Token)).AssertForbidden();
        (await client.GetAsync("/v1/harness/status/409", Token)).AssertConflict();
        (await client.GetAsync("/v1/harness/status/429", Token)).AssertTooManyRequests();
        (await client.GetAsync("/v1/harness/status/500", Token)).AssertServerError();

        var plain = await client.GetAsync("/v1/harness/text", Token);
        plain.AssertOk().AssertSee("plain").AssertDontSee("missing");
        Assert.Throws<TestAssertionException>(() => plain.AssertCreated());
        Assert.Throws<TestAssertionException>(() => plain.AssertServerError());
        Assert.Throws<TestAssertionException>(() => plain.AssertRedirect());
        Assert.Throws<TestAssertionException>(() => plain.AssertHeader("X-Missing"));
        Assert.Throws<TestAssertionException>(() => plain.AssertHeader("X-Content-Type-Options", "wrong"));
        Assert.Throws<TestAssertionException>(() => plain.AssertHeaderMissing("X-Content-Type-Options"));
        Assert.Throws<TestAssertionException>(() => plain.AssertContentType(MediaTypes.Json));
        Assert.Throws<TestAssertionException>(() => plain.AssertSee("absent"));
        Assert.Throws<TestAssertionException>(() => plain.AssertDontSee("plain"));
        Assert.Throws<TestAssertionException>(() => plain.AssertJson());
        Assert.Throws<TestAssertionException>(() => plain.AssertToon());
        Assert.Throws<TestAssertionException>(() => plain.AssertJson(new { a = 1 }));

        var longText = await client.GetAsync("/v1/harness/long-text", Token);
        var truncated = Assert.Throws<TestAssertionException>(() => longText.AssertNotFound());
        Assert.Contains("...", truncated.Message, StringComparison.Ordinal);

        var ok = await client.GetJsonAsync("/v1/harness/whoami", Token);
        ok.AssertJsonMissingValidationErrors("x");
        Assert.Throws<TestAssertionException>(() => ok.AssertJson(new { authenticated = true }));
        Assert.Throws<TestAssertionException>(() => ok.AssertExactJson(new { authenticated = false }));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonPath("authenticated", true));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonPath("missing.path", 1));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonPath<bool>("authenticated", value => value));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonPath<bool>("missing", _ => true));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonMissingPath("authenticated"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonCount(99, "roles"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonCount(1, "missing"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonCount(1, "authenticated"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonStructure("roles.*", "missing"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonValidationErrors("name"));
        Assert.Throws<TestAssertionException>(() => ok.AssertToon(new { x = 1 }));
        Assert.Equal(8, ok.AssertJsonCount(8).JsonNode()!.AsObject().Count);

        var invalid = await client.PostJsonAsync("/v1/test-widgets", new CreateWidget("", 0, null, null, null, "ABC", "steel"), Token);
        invalid.AssertJsonValidationErrorFor("name");
        Assert.Throws<TestAssertionException>(() => invalid.AssertJsonValidationErrors("missing_field"));
        Assert.Throws<TestAssertionException>(() => invalid.AssertJsonValidationErrorFor("missing_field"));
        Assert.Throws<TestAssertionException>(() => invalid.AssertJsonValidationErrorFor("name", "unmatched-substring"));
        Assert.Throws<TestAssertionException>(() => invalid.AssertOnlyJsonValidationErrors("name"));
        Assert.Throws<TestAssertionException>(() => invalid.AssertJsonMissingValidationErrors("name"));

        var rawToon = await client.GetAsync("/v1/harness/raw-toon", Token);
        Assert.Throws<TestAssertionException>(() => rawToon.AssertToon());

        var notFound = await client.GetAsync("/v1/harness/status/404", Token);
        Assert.Throws<TestAssertionException>(() => notFound.AssertSuccessful());

        Assert.Throws<ArgumentNullException>(() => new TestClient(null!));
        using var rawHttp = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var noAuthClient = new TestClient(rawHttp);
        Assert.Throws<InvalidOperationException>(() => noAuthClient.ActingAs("alice"));

        Assert.NotNull(new TestAssertionException());
        Assert.Equal("boom", new TestAssertionException("boom", new InvalidOperationException()).Message);
        Assert.True(ok.AssertJsonStructure("roles").Status == 200);
        Assert.Throws<TestAssertionException>(() => ok.AssertJson(new { user_id = "not-null" }));
        Assert.Throws<TestAssertionException>(() => ok.AssertJson(new { authenticated = (object?)null }));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonStructure("roles.0"));
        Assert.Throws<TestAssertionException>(() => ok.AssertJsonStructure("roles.abc"));
        var nested = await client.PutJsonAsync("/v1/harness/echo", new { items = new[] { new { score = 1.5 } }, list = OneTwo }, Token);
        nested
            .AssertOk()
            .AssertJsonStructure("items.0.score", "items.*.score")
            .AssertJsonPath("items.0.score", 1.5m)
            .AssertJson(new { list = OneTwo });
        Assert.Throws<TestAssertionException>(() => nested.AssertJson(new { list = OneOnly }));
        Assert.Throws<TestAssertionException>(() => nested.AssertJson(new { list = OneThree }));
        Assert.Throws<TestAssertionException>(() => nested.AssertJson(new { list = new { nested = 1 } }));
    }

    private static WebApplication CreateApp() =>
        TestApi.Create(Widgets.Setup(services: services =>
        {
            TestAuth.Configure(services);
            TestAuth.Configure(services);
            services.AddTransient(_ => new TestHarnessController());
            services.AddTransient(_ => new NegotiationProbeController());
            services.AddRequestValidator(new InlineValidator<Dictionary<string, object?>>());
            services.AddRequestValidator(new InlineValidator<NegotiationProbeController.SamplePayload>());
            services.AddRequestValidator(new InlineValidator<NegotiationProbeController.SamplePatch>());
            TestRoutes.Controllers(typeof(WidgetsController), typeof(TestHarnessController), typeof(NegotiationProbeController))(services);
        }) with
        {
            Middleware = app => TestAuth.Use(app),
        });
}
