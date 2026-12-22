using System.Diagnostics;
using System.Security.Cryptography;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Feature.Bootstrap;

public sealed class EndToEndJourneyTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("e2e-journey ");
    private string Root => directory.FullName;

    public EndToEndJourneyTests()
    {
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(Root, ".env.example"));
        EnvironmentFile.Initialize(Root);
    }

    public void Dispose() => directory.Delete(true);

    [Fact]
    public async Task AuthenticatedValidatedIdempotentJourneyPropagatesContextNegotiatesToonAndIssuesSignedUrl()
    {
        using var traceCapture = StartTraceListener();
        var state = new JourneyState();
        QueueFake? queueFake = null;
        BroadcastFake? broadcastFake = null;
        MailFake? mailFake = null;
        ProcessFake? processFake = null;

        await using var app = CreateJourneyApp(state, services =>
        {
            queueFake = QueueFake.Register(services);
            broadcastFake = BroadcastFake.Register(services);
            mailFake = MailFake.Register(services);
            processFake = ProcessFake.Register(services)
                .Fake("echo *", ProcessFake.Result(output: "order-processed\n"))
                .PreventStrayProcesses();
        });
        var client = await app.StartTestClientAsync(Token);

        var aliceTokens = await JourneyState.IssueJwtAsync(app, "alice", Token);
        var bobTokens = await JourneyState.IssueJwtAsync(app, "bob", Token);
        var alice = client.WithBearerToken(aliceTokens.AccessToken);
        var bob = client.WithBearerToken(bobTokens.AccessToken);

        // Unauthorized caller fails [Can("orders.create")] and invalid payload fails FluentValidation.
        var payload = new CreateJourneyOrderRequest("ORD-2026", 3, "buyer@example.com");
        (await bob.WithIdempotencyKey("bob-denied").PostJsonAsync("/v1/journey/orders", payload, Token)).AssertForbidden();
        (await alice.WithIdempotencyKey("bad-req").PostJsonAsync("/v1/journey/orders", new CreateJourneyOrderRequest("", 0, "bad"), Token))
            .AssertUnprocessable()
            .AssertJsonValidationErrors("reference", "quantity", "customer_email");

        // Primary authenticated + validated + idempotent POST negotiating TOON.
        var created = await alice
            .AcceptToon()
            .WithIdempotencyKey("journey-key-1")
            .PostJsonAsync("/v1/journey/orders", payload, Token);

        created
            .AssertCreated()
            .AssertToon()
            .AssertContentType(MediaTypes.Toon)
            .AssertHeader("Vary", "Accept")
            .AssertHeaderMissing(IdempotencyMiddleware.ReplayedHeader)
            .AssertToonPath("reference", "ORD-2026")
            .AssertToonPath("actor", "alice")
            .AssertToonPath("execution", 1)
            .AssertToonPath("process_output", "order-processed");

        var signedUrl = created.ToonNode()!["signed_url"]!.GetValue<string>();
        Assert.Contains("signature=", signedUrl, StringComparison.Ordinal);

        // Structured log carries visible context and never leaks hidden context.
        var orderLog = Assert.Single(state.Logs, entry => entry.EventName == "journey.order.created");
        Assert.Contains("\"tenant\":\"acme\"", orderLog.Json, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"alice\"", orderLog.Json, StringComparison.Ordinal);
        Assert.Contains("\"order_ref\":\"ORD-2026\"", orderLog.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("top-secret-token-42", orderLog.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_secret", orderLog.Json, StringComparison.Ordinal);

        // Dispatched queued job carries dehydrated visible + hidden Context and W3C TraceParent.
        var queuedJob = Assert.Single(queueFake!.Payloads);
        Assert.False(string.IsNullOrWhiteSpace(queuedJob.TraceParent));
        Assert.NotNull(queuedJob.Context);
        Assert.Equal("acme", queuedJob.Context.Data["tenant"].GetString());
        Assert.Equal("top-secret-token-42", queuedJob.Context.Hidden["audit_secret"].GetString());

        // Runtime event listener, broadcast fake, mail fake, and process fake all observed the request.
        var createdEvent = Assert.Single(state.CreatedEvents);
        Assert.Equal("ORD-2026", createdEvent.Reference);
        Assert.Equal(signedUrl, createdEvent.SignedUrl);
        broadcastFake!.AssertSent("journey.order.created", record => record.Channels.Contains("orders.ORD-2026"));
        var queuedMail = Assert.Single(mailFake!.Queued);
        Assert.Equal("buyer@example.com", queuedMail.Email.To);
        processFake!.AssertRan("echo *");

        // Replaying the same Idempotency-Key with Accept: application/json returns transcoded JSON without re-running side effects.
        var replayed = await alice
            .AcceptJson()
            .WithIdempotencyKey("journey-key-1")
            .PostJsonAsync("/v1/journey/orders", payload, Token);

        replayed
            .AssertCreated()
            .AssertJson()
            .AssertContentType(MediaTypes.Json)
            .AssertHeader(IdempotencyMiddleware.ReplayedHeader, "true")
            .AssertJsonPath("reference", "ORD-2026")
            .AssertJsonPath("execution", 1)
            .AssertJsonPath("signed_url", signedUrl);

        Assert.Equal(1, state.OrderExecutions);
        Assert.Single(queueFake.Payloads);
        Assert.Single(mailFake.Queued);
        Assert.Single(broadcastFake.Recorded);

        // Calling the returned temporary signed URL succeeds; tampered URL returns 403 and is [DontReport].
        (await client.GetJsonAsync(signedUrl, Token))
            .AssertOk()
            .AssertJsonPath("verified", true)
            .AssertJsonPath("reference", "ORD-2026");

        var reportedBeforeTamper = state.ReportedExceptions.Count;
        var tamperedUrl = signedUrl.Replace("ORD-2026", "ORD-9999", StringComparison.Ordinal);
        (await client.GetJsonAsync(tamperedUrl, Token))
            .AssertForbidden()
            .AssertJsonPath("code", "forbidden");
        Assert.Equal(reportedBeforeTamper, state.ReportedExceptions.Count);
        Assert.DoesNotContain(state.ReportedExceptions, ex => ex is InvalidSignatureException);
    }

    [Fact]
    public async Task ExceptionHandlingAndMaintenanceModeWorkEndToEndAcrossHttpAndConsole()
    {
        var state = new JourneyState();
        await using var app = CreateJourneyApp(state, services =>
        {
            services.AddScoped(_ => new JourneyEchoCommand());
            services.AddSingleton(new ConsoleCommandRunner([typeof(JourneyEchoCommand)]));
        });
        var client = await app.StartTestClientAsync(Token);

        // Mapped 422, 401, and 403 [DontReport] errors release the Idempotency-Key so the same key can succeed afterwards.
        const string key = "release-on-mapped-error";
        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=validation", null, Token))
            .AssertUnprocessable()
            .AssertJsonPath("code", "validation_failed");

        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=unauthorized", null, Token))
            .AssertUnauthorized();

        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=forbidden", null, Token))
            .AssertForbidden()
            .AssertJsonPath("code", "forbidden");
        Assert.DoesNotContain(state.ReportedExceptions, ex => ex is JourneyState.ForbiddenDomainException);

        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=ok", null, Token))
            .AssertOk()
            .AssertJsonPath("recovered", true)
            .AssertJsonPath("executions", 1);

        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=ok", null, Token))
            .AssertOk()
            .AssertHeader(IdempotencyMiddleware.ReplayedHeader, "true")
            .AssertJsonPath("executions", 1);

        (await client.WithIdempotencyKey(key).PostJsonAsync("/v1/journey/mapped-error?mode=mutated", null, Token))
            .AssertStatus(System.Net.HttpStatusCode.Conflict);

        // ICommandDispatcher is available inside the HTTP application and runs registered commands.
        (await client.GetJsonAsync("/v1/journey/console-probe?text=larasharp", Token))
            .AssertOk()
            .AssertJsonPath("exit_code", 0)
            .AssertJsonPath("output", "echo:larasharp");

        // ConsoleHost shares Exceptions.Configure with the HTTP host.
        var consoleHasSharedConfig = false;
        var exitCode = await Application.Configure().RunConsoleHostAsync(Root, (services, _) =>
        {
            Assert.NotNull(services.GetRequiredService<IApplicationExceptionHandler>());
            var configurators = services.GetServices<Action<ExceptionConfiguration>>().ToArray();
            consoleHasSharedConfig = configurators.Contains(Application.ConfigureExceptions);
            return Task.FromResult(CommandExitCodes.Success);
        }, Token);
        Assert.Equal(CommandExitCodes.Success, exitCode);
        Assert.True(consoleHasSharedConfig);

        // Maintenance mode toggled through ConsoleKernel down/up controls live HTTP traffic.
        var kernel = Application.Configure().CreateConsole(Root);
        Assert.Equal(0, await kernel.RunAsync(["down", "--secret=ops-pass", "--retry=30", "--except=/v1/journey/health"], TextWriter.Null, TextWriter.Null));

        (await client.GetJsonAsync("/v1/journey/ping", Token))
            .AssertStatus(System.Net.HttpStatusCode.ServiceUnavailable)
            .AssertHeader("Retry-After", "30");

        (await client.GetJsonAsync("/v1/journey/health", Token))
            .AssertOk()
            .AssertJsonPath("healthy", true);

        (await client.WithHeader(MaintenanceModeMiddleware.SecretHeader, "ops-pass").GetJsonAsync("/v1/journey/ping", Token))
            .AssertOk()
            .AssertJsonPath("ok", true);

        Assert.Equal(0, await kernel.RunAsync(["up"], TextWriter.Null, TextWriter.Null));
        (await client.GetJsonAsync("/v1/journey/ping", Token))
            .AssertOk()
            .AssertJsonPath("ok", true);
    }

    private WebApplication CreateJourneyApp(JourneyState state, Action<IServiceCollection>? configure = null)
    {
        var signingKey = new Secret("base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                services.AddSingleton(state);
                services.AddSingleton<IEventSubscriber>(state);
                services.AddSingleton<ILogListener>(state);
                services.AddSingleton<IExceptionReportSink>(state);
                services.AddSingleton(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(JourneyState.JwtSecret) });
                new JwtAuthenticationServiceProvider().Register(services);
                services.AddGateAbility("orders.create", (actor, _) => ValueTask.FromResult(
                    actor.Name == "alice" ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny("Not allowed.")));
                services.Configure<SignedUrlOptions>(options => options.Key = signingKey);
                services.AddRequestValidator(new CreateJourneyOrderValidator());
                services.AddTransient<JourneyController>();
                TestRoutes.Controllers(typeof(JourneyController))(services);
                configure?.Invoke(services);
                var registry = services.Last(d => d.ServiceType == typeof(JobRegistry) && !d.IsKeyedService).ImplementationInstance as JobRegistry;
                registry?.Add(typeof(ProcessJourneyOrderJob));
            },
            Middleware = app => app.UseLarasharpAuthentication("jwt"),
            Exceptions = exceptions =>
            {
                exceptions.Map<JourneyState.ValidationDomainException, HttpException>(ex =>
                    HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { ["order"] = [ex.Message] }));
                exceptions.Map<JourneyState.UnauthorizedDomainException, HttpException>(_ => HttpException.FromStatus(StatusCodes.Status401Unauthorized));
                exceptions.Map<JourneyState.ForbiddenDomainException, HttpException>(ex => HttpException.Forbidden(ex.Message));
            },
        };
        return Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"], setup, Root);
    }

    private static ActivityListener StartTraceListener()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or "Larasharp.Queue",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
