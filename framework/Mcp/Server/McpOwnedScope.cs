using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Context.Contracts;
using System.Security.Claims;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Creates a new service scope and request context per call, for transports without an HTTP request.</summary>
internal sealed class McpOwnedScope(
    IServiceProvider root,
    Func<IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>>? resolveUser,
    IReadOnlySet<string>? scopes = null) : McpCallScope
{
    public override async Task<T> RunAsync<T>(
        Func<IServiceProvider, ClaimsPrincipal?, IReadOnlySet<string>?, Task<T>> action, CancellationToken cancellationToken)
    {
        var scope = root.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var services = scope.ServiceProvider;
        T result = default!;
        Task CallAsync() => BindAsync(services, async () =>
        {
            var user = resolveUser is null ? null : await resolveUser(services, cancellationToken).ConfigureAwait(false);
            if (user is not null)
                services.GetRequiredService<IAuthManager>().SetUser(user);
            result = await action(services, user, scopes).ConfigureAwait(false);
        });
        var context = services.GetService<IContextRepository>();
        await (context is null ? CallAsync() : context.ScopeAsync(CallAsync)).ConfigureAwait(false);
        return result;
    }

    private static Task BindAsync(IServiceProvider services, Func<Task> action) =>
        services.GetService<Func<IServiceProvider, Func<Task>, Task>>() is { } bind ? bind(services, action) : action();
}
