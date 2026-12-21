namespace Larasharp.Framework.Testing;

/// <summary>Opt-in test authentication middleware enabling <see cref="TestClient.ActingAs(System.Security.Claims.ClaimsPrincipal)"/> over real loopback HTTP.</summary>
public static class TestAuth
{
    /// <summary>The request header carrying the per-client test identity nonce.</summary>
    public const string HeaderName = "X-Larasharp-Test-Auth";

    /// <summary>Registers the in-memory test identity store in DI.</summary>
    public static IServiceCollection Configure(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.All(descriptor => descriptor.ServiceType != typeof(TestAuthStore)))
        {
            services.AddSingleton<TestAuthStore>();
        }

        return services;
    }

    /// <summary>Applies test authentication middleware that populates <c>HttpContext.User</c> from <see cref="HeaderName"/>.</summary>
    public static IApplicationBuilder Use(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue(HeaderName, out var values)
                && values.Count > 0
                && values[0] is { Length: > 0 } token
                && context.RequestServices.GetService<TestAuthStore>() is { } store
                && store.TryGet(token, out var principal))
            {
                context.User = principal;
            }

            await next().ConfigureAwait(false);
        });
    }
}
