using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;

namespace Larasharp.Framework.Authentication;

/// <summary>Thread-safe registry for runtime custom authentication guards registered via Extend or ViaRequest.</summary>
public sealed class AuthGuardRegistry
{
    private readonly ConcurrentDictionary<string, Func<IServiceProvider, IAuthGuard>> factories =
        new(StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<string> Names => factories.Keys;

    public void Extend(string name, IAuthGuard guard)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(guard);
        factories[name] = _ => guard;
    }

    public void ViaRequest(
        string name,
        Func<AuthRequest, IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolver);
        factories[name] = services => new RequestAuthGuard(name, resolver, services);
    }

    internal bool TryResolve(string name, IServiceProvider services, [NotNullWhen(true)] out IAuthGuard? guard)
    {
        if (factories.TryGetValue(name, out var factory))
        {
            guard = factory(services);
            return true;
        }

        guard = null;
        return false;
    }
}
