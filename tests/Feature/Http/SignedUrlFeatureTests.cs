using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Http;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

[SuppressMessage("Usage", "CA2234:Pass system uri objects instead of strings", Justification = "Feature tests exercise string URL signing overloads directly.")]
public sealed class SignedUrlFeatureTests
{
    private static CancellationToken Token => TestApi.Cancellation;

    [Fact]
    public async Task SignedAttributeEnforcesValidTamperedExpiredAndDontReportResponses()
    {
        var sink = new CapturingSink();
        await using var app = CreateApp(sink);
        var clock = app.Service<Clock>();
        clock.Freeze(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var (client, baseUrl, signer) = await StartAsync(app);

        var validUrl = signer.TemporarySign($"{baseUrl}/v1/signed/protected?item=42", TimeSpan.FromMinutes(5));
        (await client.GetJsonAsync(validUrl, Token))
            .AssertOk()
            .AssertJsonPath("ok", true)
            .AssertJsonPath("item", "42");

        (await client.GetJsonAsync("/v1/signed/protected?item=42", Token))
            .AssertForbidden()
            .AssertJsonPath("code", "forbidden")
            .AssertJsonPath("message", "Invalid signature.");

        var tamperedUrl = validUrl.Replace("item=42", "item=99", StringComparison.Ordinal);
        (await client.GetJsonAsync(tamperedUrl, Token))
            .AssertForbidden()
            .AssertJsonPath("code", "forbidden")
            .AssertJsonPath("message", "Invalid signature.");

        (await client.GetToonAsync(tamperedUrl, Token))
            .AssertForbidden()
            .AssertToon()
            .AssertContentType(MediaTypes.Toon)
            .AssertToonPath("code", "forbidden")
            .AssertToonPath("message", "Invalid signature.");

        clock.Advance(TimeSpan.FromMinutes(5));
        (await client.GetJsonAsync(validUrl, Token))
            .AssertForbidden()
            .AssertJsonPath("code", "forbidden");

        Assert.Empty(sink.Entries);
    }

    [Fact]
    public async Task RelativeAndIgnoreQueryAttributesValidateAcrossHostsAndTrackingParams()
    {
        await using var app = CreateApp();
        var (client, baseUrl, signer) = await StartAsync(app);

        var relativeSigned = signer.Sign("https://public.example.com/v1/signed/relative?doc=invoice", absolute: false);
        Assert.StartsWith("/v1/signed/relative?doc=invoice&signature=", relativeSigned, StringComparison.Ordinal);

        (await client.WithHeader("Host", "proxy.internal.test").GetJsonAsync(relativeSigned, Token))
            .AssertOk()
            .AssertJsonPath("relative", true)
            .AssertJsonPath("doc", "invoice");

        (await client.GetJsonAsync(relativeSigned + "&extra=1", Token))
            .AssertForbidden();

        var trackedSigned = signer.Sign($"{baseUrl}/v1/signed/tracked?campaign=spring");
        (await client.GetJsonAsync(trackedSigned + "&utm_source=email", Token))
            .AssertOk()
            .AssertJsonPath("tracked", true)
            .AssertJsonPath("campaign", "spring");

        (await client.GetJsonAsync(trackedSigned + "&utm_source=email&other=1", Token))
            .AssertForbidden();
    }

    [Fact]
    public async Task RequestSignedExtensionsValidateInsideControllerActions()
    {
        await using var app = CreateApp();
        var (client, baseUrl, signer) = await StartAsync(app);

        var absoluteSigned = signer.Sign($"{baseUrl}/v1/signed/manual?mode=abs");
        (await client.GetJsonAsync(absoluteSigned, Token))
            .AssertOk()
            .AssertJsonPath("absolute", true)
            .AssertJsonPath("relative", false)
            .AssertJsonPath("ignoring", true)
            .AssertJsonPath("ignoring_relative", false);

        (await client.GetJsonAsync(absoluteSigned + "&utm_source=newsletter", Token))
            .AssertOk()
            .AssertJsonPath("absolute", false)
            .AssertJsonPath("ignoring", true);

        var relativeSigned = signer.Sign("/v1/signed/manual?mode=rel", absolute: false);
        (await client.GetJsonAsync(relativeSigned + "&utm_source=newsletter", Token))
            .AssertOk()
            .AssertJsonPath("absolute", false)
            .AssertJsonPath("relative", false)
            .AssertJsonPath("ignoring", false)
            .AssertJsonPath("ignoring_relative", true);
    }

    private static WebApplication CreateApp(IExceptionReportSink? sink = null)
    {
        var signingKey = new Secret("base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        return TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(SignedUrlTestController))(services);
                services.Configure<SignedUrlOptions>(options => options.Key = signingKey);
                if (sink is not null)
                    services.AddSingleton(sink);
            },
        });
    }

    private static async Task<(TestClient Client, string BaseUrl, ISignedUrlGenerator Signer)> StartAsync(WebApplication app)
    {
        var client = await app.StartTestClientAsync(Token).ConfigureAwait(false);
        return (client, app.Urls.Single(), app.Service<ISignedUrlGenerator>());
    }

    private sealed class CapturingSink : IExceptionReportSink
    {
        public ConcurrentQueue<Exception> Entries { get; } = new();

        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            Entries.Enqueue(exception);
            return Task.CompletedTask;
        }
    }
}
