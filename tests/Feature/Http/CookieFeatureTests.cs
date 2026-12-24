using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class CookieFeatureTests
{
    private static CancellationToken Token => TestApi.Cancellation;

    [Fact]
    public async Task EncryptsQueuedAndDirectCookiesRejectsTamperingAndNameSwapAndSupportsRotation()
    {
        var oldKey = Encrypter.GenerateKey();
        var newKey = Encrypter.GenerateKey();
        var oldEncrypter = new Encrypter(oldKey);
        var encrypter = new Encrypter(newKey, previousKeys: [oldKey]);

        await using var app = CreateApp(encrypter, except: ["public_theme"]);
        var client = await app.StartTestClientAsync(Token);

        var setResponse = (await client.PostJsonAsync("/v1/test-cookies/set?name=prefs&value=compact", cancellationToken: Token))
            .AssertOk();
        var encryptedCookie = ExtractCookieValue(setResponse, "prefs");
        Assert.NotEqual("compact", encryptedCookie);

        (await client.WithHeader("Cookie", $"prefs={encryptedCookie}")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", true)
            .AssertJsonPath("value", "compact");

        // Name-swap attack: send ciphertext generated for 'prefs' under name 'other'.
        (await client.WithHeader("Cookie", $"other={encryptedCookie}")
            .GetJsonAsync("/v1/test-cookies/read?name=other", Token))
            .AssertOk()
            .AssertJsonPath("exists", false)
            .AssertJsonPath("value", null);

        // Tampered (envelope, ciphertext, and tag) and raw plaintext cookies are treated as absent.
        (await client.WithHeader("Cookie", $"prefs={encryptedCookie[..^4]}AAAA")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", false);
        var rawEncrypted = Uri.UnescapeDataString(encryptedCookie);
        (await client.WithHeader("Cookie", $"prefs={Uri.EscapeDataString(CookiePayloadTamper.FlipBase64Field(rawEncrypted, "value"))}")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", false);
        (await client.WithHeader("Cookie", $"prefs={Uri.EscapeDataString(CookiePayloadTamper.FlipBase64Field(rawEncrypted, "tag"))}")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", false);
        (await client.WithHeader("Cookie", "prefs=plaintext-value")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", false);

        // Hostile invalid UTF-8 / lone surrogate cookies are treated as absent, not 500.
        var loneSurrogate = Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"iv\":\"\\ud800\"}")));
        (await client.WithHeader("Cookie", $"prefs={loneSurrogate}")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", false);

        // Key rotation: cookie encrypted with previous key decrypts cleanly.
        var rotated = oldEncrypter.EncryptString(CookieValuePrefix.Create("prefs", oldKey) + "from-old-key");
        (await client.WithHeader("Cookie", $"prefs={Uri.EscapeDataString(rotated)}")
            .GetJsonAsync("/v1/test-cookies/read?name=prefs", Token))
            .AssertOk()
            .AssertJsonPath("exists", true)
            .AssertJsonPath("value", "from-old-key");

        // Excepted cookie stays plaintext on both outgoing and incoming paths.
        var exceptedSet = (await client.PostJsonAsync("/v1/test-cookies/set?name=public_theme&value=dark", cancellationToken: Token))
            .AssertOk();
        Assert.Equal("dark", ExtractCookieValue(exceptedSet, "public_theme"));
        (await client.WithHeader("Cookie", "public_theme=dark")
            .GetJsonAsync("/v1/test-cookies/read?name=public_theme", Token))
            .AssertOk()
            .AssertJsonPath("value", "dark");

        // Direct Response.Cookies.Append is also encrypted.
        var directSet = (await client.PostJsonAsync("/v1/test-cookies/set-direct?name=direct&value=secret-direct", cancellationToken: Token))
            .AssertOk();
        var directCipher = ExtractCookieValue(directSet, "direct");
        Assert.NotEqual("secret-direct", directCipher);
        (await client.WithHeader("Cookie", $"direct={directCipher}")
            .GetJsonAsync("/v1/test-cookies/read?name=direct", Token))
            .AssertOk()
            .AssertJsonPath("value", "secret-direct");

        // Forget emits an empty expired cookie.
        var forgetResponse = (await client.PostJsonAsync("/v1/test-cookies/forget?name=prefs", cancellationToken: Token))
            .AssertOk();
        Assert.Equal(string.Empty, ExtractCookieValue(forgetResponse, "prefs"));
        Assert.Contains("expires=thu, 01 jan 1970", FindSetCookie(forgetResponse, "prefs"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FlushesCookiesOnErrorResponsesAndStreamingResponsesAndIsolatesConcurrentRequests()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var gate = new CookieConcurrencyGate();
        await using var app = CreateApp(encrypter, services => services.AddSingleton(gate));
        var client = await app.StartTestClientAsync(Token);

        // Queued cookie is written encrypted even when the action throws an HttpException.
        var errorResponse = (await client.PostJsonAsync("/v1/test-cookies/error?name=err_cookie&value=kept", cancellationToken: Token))
            .AssertBadRequest();
        var errCipher = ExtractCookieValue(errorResponse, "err_cookie");
        Assert.NotEqual("kept", errCipher);
        (await client.WithHeader("Cookie", $"err_cookie={errCipher}")
            .GetJsonAsync("/v1/test-cookies/read?name=err_cookie", Token))
            .AssertOk()
            .AssertJsonPath("value", "kept");

        // Streaming response writes queued cookie before first chunk.
        var streamResponse = (await client.GetAsync("/v1/test-cookies/stream?name=stream_c&value=chunked", Token))
            .AssertOk();
        Assert.Equal("chunk-1\nchunk-2\n", streamResponse.Body);
        var streamCipher = ExtractCookieValue(streamResponse, "stream_c");
        (await client.WithHeader("Cookie", $"stream_c={streamCipher}")
            .GetJsonAsync("/v1/test-cookies/read?name=stream_c", Token))
            .AssertOk()
            .AssertJsonPath("value", "chunked");

        // Oversized encrypted cookie fails clearly instead of silent drop.
        (await client.PostJsonAsync("/v1/test-cookies/oversized", cancellationToken: Token))
            .AssertServerError();

        // Appending or queueing a cookie after a streaming response has already started throws immediately inside the action.
        var lateAppend = (await client.GetAsync("/v1/test-cookies/late-append", Token)).AssertOk();
        Assert.Contains("InvalidOperationException:", lateAppend.Body, StringComparison.Ordinal);
        Assert.Contains("already started", lateAppend.Body, StringComparison.OrdinalIgnoreCase);

        var lateQueue = (await client.GetAsync("/v1/test-cookies/late-queue", Token)).AssertOk();
        Assert.Contains(
            "InvalidOperationException:Cannot queue cookies after the HTTP response has already started.",
            lateQueue.Body,
            StringComparison.Ordinal);

        // Two concurrent requests never leak queued cookies across scopes.
        var taskA = client.GetJsonAsync("/v1/test-cookies/concurrent?value=alpha", Token);
        var taskB = client.GetJsonAsync("/v1/test-cookies/concurrent?value=beta", Token);
        var responses = await Task.WhenAll(taskA, taskB);

        await AssertCookieDecryptsToAsync(client, responses[0], "req_cookie", "alpha");
        await AssertCookieDecryptsToAsync(client, responses[1], "req_cookie", "beta");
    }

    [Fact]
    public async Task MaintenanceBypassAndJwtCookieAuthWorkWithEncryptedAndExceptedCookies()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var jwtSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var maintenance = new StaticMaintenanceMode(new MaintenancePayload(
            Status: 503,
            RetryAfterSeconds: 60,
            Message: "Maintenance",
            Secret: "bypass-secret",
            Except: []));

        await using var encryptedJwtApp = CreateApp(
            encrypter,
            services =>
            {
                services.AddSingleton<IMaintenanceMode>(maintenance);
                services.AddSingleton(new JwtOptions
                {
                    SigningKey = JwtSigningKey.FromSymmetric(new Secret(jwtSecret)),
                    CookieName = "jwt_token",
                });
                new AuthenticationServiceProvider().Register(services);
                new JwtAuthenticationServiceProvider().Register(services);
            },
            middleware: pipeline => pipeline.UseLarasharpAuthentication("jwt"));

        var client = await encryptedJwtApp.StartTestClientAsync(Token);

        // Maintenance bypass cookie works by default with UseCookies active.
        (await client.GetJsonAsync("/v1/test-cookies/read?name=any", Token)).AssertStatus(503);
        var bypassCookie = maintenance.Current()!.CookieToken()!;
        (await client.WithHeader("Cookie", $"{MaintenanceModeMiddleware.BypassCookie}={bypassCookie}")
            .GetJsonAsync("/v1/test-cookies/read?name=any", Token))
            .AssertOk();

        // JWT_COOKIE_NAME works when encrypted.
        var guard = encryptedJwtApp.Service<IAuthManager>().Guard("jwt");
        var issued = await guard.IssueAsync(new AuthUser("user-42"), cancellationToken: Token);
        var setJwt = (await client.WithHeader("Cookie", $"{MaintenanceModeMiddleware.BypassCookie}={bypassCookie}")
            .PostJsonAsync($"/v1/test-cookies/set?name=jwt_token&value={Uri.EscapeDataString(issued.AccessToken)}", cancellationToken: Token))
            .AssertOk();
        var encryptedJwt = ExtractCookieValue(setJwt, "jwt_token");

        (await client.WithHeader("Cookie", $"{MaintenanceModeMiddleware.BypassCookie}={bypassCookie}; jwt_token={encryptedJwt}")
            .GetJsonAsync("/v1/test-cookies/jwt-me", Token))
            .AssertOk()
            .AssertJsonPath("user_id", "user-42");

        // Plaintext JWT cookie is rejected when not excepted.
        (await client.WithHeader("Cookie", $"{MaintenanceModeMiddleware.BypassCookie}={bypassCookie}; jwt_token={issued.AccessToken}")
            .GetJsonAsync("/v1/test-cookies/jwt-me", Token))
            .AssertUnauthorized();

        // JWT_COOKIE_NAME also works when explicitly excepted.
        await using var exceptedJwtApp = CreateApp(
            encrypter,
            services =>
            {
                services.AddSingleton(new JwtOptions
                {
                    SigningKey = JwtSigningKey.FromSymmetric(new Secret(jwtSecret)),
                    CookieName = "jwt_token",
                });
                new AuthenticationServiceProvider().Register(services);
                new JwtAuthenticationServiceProvider().Register(services);
            },
            middleware: pipeline => pipeline.UseLarasharpAuthentication("jwt"),
            except: ["jwt_token"]);

        var exceptedClient = await exceptedJwtApp.StartTestClientAsync(Token);
        (await exceptedClient.WithHeader("Cookie", $"jwt_token={issued.AccessToken}")
            .GetJsonAsync("/v1/test-cookies/jwt-me", Token))
            .AssertOk()
            .AssertJsonPath("user_id", "user-42");
    }

    [Fact]
    public async Task IdempotencyHashesDecryptedCookiesAndDoesNotReplaySetCookie()
    {
        var key = Encrypter.GenerateKey();
        var encrypter = new Encrypter(key);
        var counter = new CookieExecutionCounter();

        await using var app = CreateApp(encrypter, services => services.AddSingleton(counter));
        var client = await app.StartTestClientAsync(Token);

        var cipher1 = Uri.EscapeDataString(encrypter.EncryptString(CookieValuePrefix.Create("client_state", key) + "same-state"));
        var cipher2 = Uri.EscapeDataString(encrypter.EncryptString(CookieValuePrefix.Create("client_state", key) + "same-state"));
        Assert.NotEqual(cipher1, cipher2);

        var first = (await client
            .WithIdempotencyKey("cookie-idem-1")
            .WithHeader("Cookie", $"client_state={cipher1}")
            .PostJsonAsync("/v1/test-cookies/idempotent", cancellationToken: Token))
            .AssertOk()
            .AssertJsonPath("count", 1)
            .AssertJsonPath("seen", "same-state");
        Assert.True(first.Headers.ContainsKey("Set-Cookie"));

        // Retry with a different ciphertext that decrypts to the exact same cookie value must replay.
        var replay = (await client
            .WithIdempotencyKey("cookie-idem-1")
            .WithHeader("Cookie", $"client_state={cipher2}")
            .PostJsonAsync("/v1/test-cookies/idempotent", cancellationToken: Token))
            .AssertOk()
            .AssertHeader(IdempotencyMiddleware.ReplayedHeader, "true")
            .AssertJsonPath("count", 1)
            .AssertJsonPath("seen", "same-state");

        Assert.Equal(1, counter.Count);
        Assert.False(replay.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task OversizedCookieInIdempotentActionFailsInsideActionAndDoesNotReplayOk()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var counter = new CookieExecutionCounter();
        await using var app = CreateApp(encrypter, services => services.AddSingleton(counter));
        var client = await app.StartTestClientAsync(Token);

        (await client
            .WithIdempotencyKey("oversized-idem-1")
            .PostJsonAsync("/v1/test-cookies/idempotent-oversized", cancellationToken: Token))
            .AssertServerError();

        (await client
            .WithIdempotencyKey("oversized-idem-1")
            .PostJsonAsync("/v1/test-cookies/idempotent-oversized", cancellationToken: Token))
            .AssertServerError();
    }

    [Fact]
    public async Task DirectJarQueueWithoutUseCookiesFailsInsteadOfSilentlyDropping()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(CookieTestController)),
        });
        var client = await app.StartTestClientAsync(Token);

        (await client.PostJsonAsync("/v1/test-cookies/direct-jar-queue", cancellationToken: Token))
            .AssertServerError();
    }

    [Fact]
    public async Task ChunkedAspNetCookieAuthenticationWorksWhenWildcardExcepted()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                services.AddSingleton<IEncrypter>(encrypter);
                services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                    .AddCookie();
                services.AddAuthorization();
            },
            Middleware = pipeline =>
            {
                pipeline.UseCookies(options => options.Except.Add(".AspNetCore.Cookies*"));
                pipeline.UseAuthentication();
                pipeline.UseAuthorization();
                pipeline.Map("/v1/test-cookies/signin-chunked", branch => branch.Run(async ctx =>
                {
                    var claims = Enumerable.Range(0, 80)
                        .Select(i => new Claim($"role_{i}", new string('r', 40)))
                        .Prepend(new Claim(ClaimTypes.Name, "chunked-user"));
                    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
                    await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal).ConfigureAwait(false);
                    ctx.Response.StatusCode = StatusCodes.Status200OK;
                }));
                pipeline.Map("/v1/test-cookies/whoami-chunked", branch => branch.Run(async ctx =>
                {
                    await ctx.Response.WriteAsync(ctx.User.Identity?.Name ?? "anonymous").ConfigureAwait(false);
                }));
            },
        });
        var client = await app.StartTestClientAsync(Token);

        var signIn = (await client.GetAsync("/v1/test-cookies/signin-chunked", Token)).AssertOk();
        Assert.True(signIn.Headers.TryGetValue("Set-Cookie", out var rawSetCookies));
        var setCookies = rawSetCookies.ToArray();
        Assert.True(setCookies.Length >= 2, $"Expected chunked auth cookies, got {setCookies.Length}.");

        var cookieHeader = string.Join("; ", setCookies.Select(h => h.Split(';')[0]));
        var whoami = (await client.WithHeader("Cookie", cookieHeader)
            .GetAsync("/v1/test-cookies/whoami-chunked", Token))
            .AssertOk();
        Assert.Equal("chunked-user", whoami.Body);
    }

    [Fact]
    public async Task StatusCodePagesReExecuteBeforeUseCookiesPreservesCookiesWithoutDuplicates()
    {
        var key = Encrypter.GenerateKey();
        var encrypter = new Encrypter(key);
        var encrypted = Uri.EscapeDataString(encrypter.EncryptString(CookieValuePrefix.Create("session", key) + "kept-val"));

        await using var app = CreateCustomPipelineApp(encrypter, pipeline =>
        {
            pipeline.UseStatusCodePagesWithReExecute("/v1/test-cookies/reexecute-error");
            pipeline.UseCookies();
        });
        var client = await app.StartTestClientAsync(Token);

        var response = await client.WithHeader("Cookie", $"session={encrypted}")
            .GetJsonAsync("/v1/test-cookies/not-found-cookie", Token);
        response.AssertJsonPath("seen", "kept-val");
        Assert.True(response.Headers.TryGetValue("Set-Cookie", out var setCookies));
        Assert.Single(setCookies, h => h.StartsWith("before_reexecute=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UseCookiesWithoutAppKeyFailsAtStartupInProduction()
    {
        using var fixture = new Fixture();
        var content = (await File.ReadAllTextAsync(fixture.PathName, Token))
            .Replace("APP_ENV=local", "APP_ENV=production", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=strong-prod-password", StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me", "FILESYSTEM_KEY=" + new string('a', 64), StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, Token);
        var options = ApplicationOptions.Load(fixture.PathName);

        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(options);
        new EncryptionServiceProvider().Register(builder.Services);
        await using var app = builder.Build();

        Assert.Throws<MissingAppKeyException>(() => app.UseCookies());
        app.UseCookies(cookieOptions => cookieOptions.Encrypt = false);

        var bareBuilder = WebApplication.CreateBuilder();
        await using var bareApp = bareBuilder.Build();
        Assert.Throws<InvalidOperationException>(() => bareApp.UseCookies());
    }

    [Fact]
    public async Task OuterExceptionHandlerAndResponseClearPreserveQueuedCookies()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        await using var app = CreateCustomPipelineApp(encrypter, pipeline =>
        {
            pipeline.UseExceptionHandler(new ExceptionHandlerOptions
            {
                ExceptionHandler = async ctx =>
                {
                    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await ctx.Response.WriteAsync("outer-error").ConfigureAwait(false);
                },
            });
            pipeline.Use(async (ctx, next) =>
            {
                await next(ctx).ConfigureAwait(false);
                if (ctx.Request.Query.ContainsKey("clear"))
                {
                    ctx.Response.Clear();
                    ctx.Response.StatusCode = StatusCodes.Status200OK;
                    await ctx.Response.WriteAsync("cleared").ConfigureAwait(false);
                }
                else if (ctx.Request.Query.ContainsKey("throwAfter"))
                {
                    throw new InvalidOperationException("outer-boom");
                }
            });
            pipeline.UseCookies();
            pipeline.Map("/v1/test-cookies/queue-only", branch => branch.Run(ctx =>
            {
                ctx.QueueCookie(ctx.Request.Query["name"]!, ctx.Request.Query["value"]!);
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            }));
        });
        var client = await app.StartTestClientAsync(Token);

        var cleared = (await client.PostJsonAsync("/v1/test-cookies/queue-only?name=kept_clear&value=v1&clear=1", cancellationToken: Token))
            .AssertOk();
        await AssertCookieDecryptsToAsync(client, cleared, "kept_clear", "v1");

        var thrown = (await client.PostJsonAsync("/v1/test-cookies/queue-only?name=kept_throw&value=v2&throwAfter=1", cancellationToken: Token))
            .AssertServerError();
        await AssertCookieDecryptsToAsync(client, thrown, "kept_throw", "v2");
    }

    [Fact]
    public Task ExceptionHandlerWithCreateScopeForErrorsPreservesOriginalAndHandlerCookies() =>
        AssertScopedErrorHandlerCookiesAsync(
            "/v1/test-cookies/scoped-error-handler",
            useCookiesInsideHandler: true,
            ("orig_only", "from-orig"),
            ("handler_only", "from-handler"),
            ("shared", "from-handler"));

    [Fact]
    public async Task SecondUseCookiesWithOptionsAndLoneWildcardThrowAtStartup()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());

        var builder1 = WebApplication.CreateBuilder();
        builder1.Services.AddSingleton<IEncrypter>(encrypter);
        await using var app1 = builder1.Build();
        app1.UseCookies();
        app1.UseCookies(); // Idempotent without options.
        var secondError = Assert.Throws<InvalidOperationException>(() => app1.UseCookies(o => o.Except.Add("theme")));
        Assert.Contains("UseCookies", secondError.Message, StringComparison.Ordinal);

        var builder2 = WebApplication.CreateBuilder();
        builder2.Services.AddSingleton<IEncrypter>(encrypter);
        await using var app2 = builder2.Build();
        var wildcardError = Assert.Throws<ArgumentException>(() => app2.UseCookies(o => o.Except.Add("*")));
        Assert.Contains("Encrypt = false", wildcardError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusCodePagesReExecuteSameCookieSendsSingleHeader()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        await using var app = CreateCustomPipelineApp(encrypter, pipeline =>
        {
            pipeline.UseStatusCodePagesWithReExecute("/v1/test-cookies/reexecute-shared");
            pipeline.UseCookies();
        });
        var client = await app.StartTestClientAsync(Token);

        var response = await client.GetJsonAsync("/v1/test-cookies/not-found-shared", Token);
        await AssertCookieDecryptsToAsync(client, response, "shared", "from-reexecute");
    }

    [Fact]
    public async Task CustomCookieJarEnforcesLateQueueAndSizeValidation()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        await using var app = CreateApp(
            encrypter,
            services => services.AddScoped<Larasharp.Framework.Http.Contracts.ICookieJar>(_ => new CustomCookieJar()));
        var client = await app.StartTestClientAsync(Token);

        var set = (await client.PostJsonAsync("/v1/test-cookies/set?name=custom_ok&value=works", cancellationToken: Token))
            .AssertOk();
        await AssertCookieDecryptsToAsync(client, set, "custom_ok", "works");

        await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync("/v1/test-cookies/custom-jar-late", Token));
        (await client.PostJsonAsync("/v1/test-cookies/custom-jar-oversized-helper", cancellationToken: Token))
            .AssertServerError();
        (await client.PostJsonAsync("/v1/test-cookies/custom-jar-oversized-direct", cancellationToken: Token))
            .AssertServerError();
    }

    [Fact]
    public Task ReenteringUseCookiesInScopedErrorHandlerAttachesDirectInjectedJar() =>
        AssertScopedErrorHandlerCookiesAsync(
            "/v1/test-cookies/scoped-error-handler-direct-jar",
            useCookiesInsideHandler: true,
            ("reentry_direct", "attached-on-reentry"));

    [Fact]
    public Task HttpContextCookiesAttachesJarInsideScopedErrorHandlerWhenUseCookiesIsOuter() =>
        AssertScopedErrorHandlerCookiesAsync(
            "/v1/test-cookies/scoped-error-handler-cookies-property",
            useCookiesInsideHandler: false,
            ("from_cookies_helper", "attached-by-helper"),
            ("orig_only", "from-orig"));

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task DisposedErrorScopeJarPreservesCookiesAndRulesInBothMiddlewareOrders(
        bool useCookiesInsideHandler,
        bool writeBody)
    {
        var encrypter = new CountingCompactEncrypter();
        var handlerPath = writeBody
            ? "/v1/test-cookies/scoped-error-handler-with-body"
            : "/v1/test-cookies/scoped-error-handler-no-body";

        await using var app = CreateCustomPipelineApp(
            encrypter,
            pipeline =>
            {
                void RegisterHandler() => pipeline.UseExceptionHandler(new ExceptionHandlerOptions
                {
                    ExceptionHandlingPath = handlerPath,
                    CreateScopeForErrors = true,
                });

                void RegisterInnerOnStarting() => pipeline.Use((ctx, next) =>
                {
                    if (ctx.Request.Path.StartsWithSegments("/v1/test-cookies/throw-for-disposed-jar", StringComparison.Ordinal))
                    {
                        ctx.Response.OnStarting(() =>
                        {
                            ctx.QueueCookie("on_starting_cookie", "from-on-starting");
                            return Task.CompletedTask;
                        });
                    }

                    return next(ctx);
                });

                if (useCookiesInsideHandler)
                {
                    RegisterHandler();
                    pipeline.UseCookies();
                    RegisterInnerOnStarting();
                }
                else
                {
                    pipeline.UseCookies();
                    RegisterInnerOnStarting();
                    RegisterHandler();
                }
            },
            services =>
            {
                services.RemoveAll<IExceptionHandler>();
                services.AddScoped<Larasharp.Framework.Http.Contracts.ICookieJar>(_ => new ThrowAfterDisposeCookieJar());
            });
        var client = await app.StartTestClientAsync(Token);

        var response = (await client.GetAsync("/v1/test-cookies/throw-for-disposed-jar", Token))
            .AssertServerError();

        await AssertCookieDecryptsToAsync(client, response, "orig_only", "from-orig");
        await AssertCookieDecryptsToAsync(client, response, "handler_only", "from-handler");
        await AssertCookieDecryptsToAsync(client, response, "shared", "from-handler");
        await AssertCookieDecryptsToAsync(client, response, "forget_then_set", "revived");
        await AssertCookieDecryptsToAsync(client, response, "on_starting_cookie", "from-on-starting");

        var deletedHeader = FindSetCookie(response, "set_then_forget");
        Assert.Equal(string.Empty, ExtractCookieValue(response, "set_then_forget"));
        Assert.Contains("expires=thu, 01 jan 1970", deletedHeader, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DisposedScopedStatusCodeReExecuteJarPreservesCookiesWithoutBody()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        await using var app = CreateCustomPipelineApp(
            encrypter,
            pipeline =>
            {
                pipeline.UseCookies();
                pipeline.Use(async (ctx, next) =>
                {
                    await next(ctx).ConfigureAwait(false);
                    if (ctx.Response.StatusCode == StatusCodes.Status404NotFound && !ctx.Response.HasStarted)
                    {
                        var originalServices = ctx.RequestServices;
                        var errorScope = originalServices.CreateAsyncScope();
                        await using (errorScope.ConfigureAwait(false))
                        {
                            ctx.RequestServices = errorScope.ServiceProvider;
                            try
                            {
                                ctx.QueueCookie("reexec_only", "from-reexec");
                                ctx.QueueCookie("shared", "from-reexec");
                                ctx.ForgetCookie("set_then_forget");
                                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                            }
                            finally
                            {
                                ctx.RequestServices = originalServices;
                            }
                        }
                    }
                });
                pipeline.Map("/v1/test-cookies/scoped-404", branch => branch.Run(ctx =>
                {
                    ctx.QueueCookie("orig_only", "from-orig");
                    ctx.QueueCookie("shared", "from-orig");
                    ctx.QueueCookie("set_then_forget", "old");
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }));
            },
            services => services.AddScoped<Larasharp.Framework.Http.Contracts.ICookieJar>(_ => new ThrowAfterDisposeCookieJar()));
        var client = await app.StartTestClientAsync(Token);

        var response = (await client.GetAsync("/v1/test-cookies/scoped-404", Token)).AssertNotFound();
        await AssertCookieDecryptsToAsync(client, response, "orig_only", "from-orig");
        await AssertCookieDecryptsToAsync(client, response, "reexec_only", "from-reexec");
        await AssertCookieDecryptsToAsync(client, response, "shared", "from-reexec");
        Assert.Equal(string.Empty, ExtractCookieValue(response, "set_then_forget"));
    }

    private static async Task AssertScopedErrorHandlerCookiesAsync(
        string handlerPath,
        bool useCookiesInsideHandler,
        params (string Name, string Expected)[] expectedCookies)
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var app = CreateCustomPipelineApp(
            encrypter,
            pipeline =>
            {
                void RegisterHandler() => pipeline.UseExceptionHandler(new ExceptionHandlerOptions
                {
                    ExceptionHandlingPath = handlerPath,
                    CreateScopeForErrors = true,
                });

                if (useCookiesInsideHandler)
                {
                    RegisterHandler();
                    pipeline.UseCookies();
                }
                else
                {
                    pipeline.UseCookies();
                    RegisterHandler();
                }
            },
            services => services.RemoveAll<IExceptionHandler>());
        await using (app.ConfigureAwait(false))
        {
            var client = await app.StartTestClientAsync(Token).ConfigureAwait(false);
            var response = (await client.GetJsonAsync("/v1/test-cookies/throw-for-scoped-handler", Token).ConfigureAwait(false))
                .AssertServerError()
                .AssertJsonPath("handled", true);
            foreach (var (name, expected) in expectedCookies)
                await AssertCookieDecryptsToAsync(client, response, name, expected).ConfigureAwait(false);
        }
    }

    private static WebApplication CreateCustomPipelineApp(
        IEncrypter encrypter,
        Action<IApplicationBuilder> middleware,
        Action<IServiceCollection>? services = null) =>
        TestApi.Create(new ApplicationBuilderOptions
        {
            Services = collection =>
            {
                TestRoutes.Controllers(typeof(CookieTestController))(collection);
                collection.AddSingleton(encrypter);
                services?.Invoke(collection);
            },
            Middleware = middleware,
        });

    private static async Task AssertCookieDecryptsToAsync(
        TestClient client,
        TestResponse response,
        string name,
        string expected)
    {
        var cipher = ExtractCookieValue(response, name);
        (await client.WithHeader("Cookie", $"{name}={cipher}")
            .GetJsonAsync($"/v1/test-cookies/read?name={name}", Token)
            .ConfigureAwait(false))
            .AssertOk()
            .AssertJsonPath("value", expected);
    }

    private static WebApplication CreateApp(
        IEncrypter encrypter,
        Action<IServiceCollection>? services = null,
        Action<IApplicationBuilder>? middleware = null,
        string[]? except = null) =>
        TestApi.Create(new ApplicationBuilderOptions
        {
            Services = collection =>
            {
                TestRoutes.Controllers(typeof(CookieTestController))(collection);
                collection.AddSingleton(encrypter);
                services?.Invoke(collection);
            },
            Middleware = pipeline =>
            {
                pipeline.UseCookies(options =>
                {
                    foreach (var name in except ?? [])
                        options.Except.Add(name);
                });
                middleware?.Invoke(pipeline);
            },
        });

    private static string FindSetCookie(TestResponse response, string name)
    {
        Assert.True(response.Headers.TryGetValue("Set-Cookie", out var headers), "Expected Set-Cookie header.");
        return Assert.Single(headers, header => header.StartsWith(name + "=", StringComparison.Ordinal));
    }

    private static string ExtractCookieValue(TestResponse response, string name)
    {
        var header = FindSetCookie(response, name);
        return header.Split(';')[0][(name.Length + 1)..];
    }

    private sealed class StaticMaintenanceMode(MaintenancePayload payload) : IMaintenanceMode
    {
        public bool IsActive => true;
        public MaintenancePayload? Current() => payload;
        public void Activate(MaintenancePayload value) => throw new NotSupportedException();
        public void Deactivate() => throw new NotSupportedException();
    }

    private sealed class CustomCookieJar : Larasharp.Framework.Http.Contracts.ICookieJar
    {
        private readonly CookieJar inner = new(new CookieDefaultsOptions { Secure = false });

        public Larasharp.Framework.Http.Contracts.HttpCookie Make(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            inner.Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite);

        public Larasharp.Framework.Http.Contracts.HttpCookie Forever(
            string name, string value, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            inner.Forever(name, value, path, domain, secure, httpOnly, sameSite);

        public Larasharp.Framework.Http.Contracts.HttpCookie Forget(string name, string? path = null, string? domain = null) =>
            inner.Forget(name, path, domain);

        public void Queue(Larasharp.Framework.Http.Contracts.HttpCookie cookie) => inner.Queue(cookie);

        public void Queue(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null) =>
            inner.Queue(name, value, lifetime, path, domain, secure, httpOnly, sameSite);

        public void Expire(string name, string? path = null, string? domain = null) => inner.Expire(name, path, domain);

        public void Unqueue(string name, string? path = null) => inner.Unqueue(name, path);

        public bool HasQueued(string name, string? path = null) => inner.HasQueued(name, path);

        public Larasharp.Framework.Http.Contracts.HttpCookie? Queued(string name, string? path = null) => inner.Queued(name, path);

        public IReadOnlyList<Larasharp.Framework.Http.Contracts.HttpCookie> GetQueuedCookies() => inner.GetQueuedCookies();
    }

    private sealed class ThrowAfterDisposeCookieJar : Larasharp.Framework.Http.Contracts.ICookieJar, IDisposable
    {
        private readonly CookieJar inner = new(new CookieDefaultsOptions { Secure = false });
        private bool disposed;

        public void Dispose() => disposed = true;

        public Larasharp.Framework.Http.Contracts.HttpCookie Make(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null)
        {
            ThrowIfDisposed();
            return inner.Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite);
        }

        public Larasharp.Framework.Http.Contracts.HttpCookie Forever(
            string name, string value, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null)
        {
            ThrowIfDisposed();
            return inner.Forever(name, value, path, domain, secure, httpOnly, sameSite);
        }

        public Larasharp.Framework.Http.Contracts.HttpCookie Forget(string name, string? path = null, string? domain = null)
        {
            ThrowIfDisposed();
            return inner.Forget(name, path, domain);
        }

        public void Queue(Larasharp.Framework.Http.Contracts.HttpCookie cookie)
        {
            ThrowIfDisposed();
            inner.Queue(cookie);
        }

        public void Queue(
            string name, string value, TimeSpan? lifetime = null, string? path = null, string? domain = null,
            bool? secure = null, bool? httpOnly = null, SameSiteMode? sameSite = null)
        {
            ThrowIfDisposed();
            inner.Queue(name, value, lifetime, path, domain, secure, httpOnly, sameSite);
        }

        public void Expire(string name, string? path = null, string? domain = null)
        {
            ThrowIfDisposed();
            inner.Expire(name, path, domain);
        }

        public void Unqueue(string name, string? path = null)
        {
            ThrowIfDisposed();
            inner.Unqueue(name, path);
        }

        public bool HasQueued(string name, string? path = null)
        {
            ThrowIfDisposed();
            return inner.HasQueued(name, path);
        }

        public Larasharp.Framework.Http.Contracts.HttpCookie? Queued(string name, string? path = null)
        {
            ThrowIfDisposed();
            return inner.Queued(name, path);
        }

        public IReadOnlyList<Larasharp.Framework.Http.Contracts.HttpCookie> GetQueuedCookies()
        {
            ThrowIfDisposed();
            return inner.GetQueuedCookies();
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
    }
}
