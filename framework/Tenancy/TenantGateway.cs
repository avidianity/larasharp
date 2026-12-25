using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Microsoft.Net.Http.Headers;

namespace Larasharp.Framework.Tenancy;

/// <summary>Finds the address and the scope of a tenant in the central database, so a test can reach it.</summary>
internal sealed class TenantGateway(TenantStore store, ITenancy tenancy, TenancyOptions options) : ITenantGateway
{
    public async Task<IReadOnlyDictionary<string, string>> FindHeadersAsync(
        string code, string? requestedHost, CancellationToken cancellationToken)
    {
        var tenant = await FindAsync(code, cancellationToken).ConfigureAwait(false);
        var shared = options.IsSharedHost(requestedHost) ? requestedHost : null;
        if (shared is null && tenant.Hostname is { } own)
            return new Dictionary<string, string> { [HeaderNames.Host] = own };
        shared ??= options.SharedHosts is [var first, ..]
            ? first
            : throw new TenancyException($"Tenant '{code}' has no hostname. Run 'tenant:hostname {code} --add=<hostname>'.");
        var (name, value) = options.Header is { } header ? (header, code)
            : tenant.Hostname is { } hostname ? (HeaderNames.Origin, "https://" + hostname)
            : throw new TenancyException($"No header can name tenant '{code}' on '{shared}'. Set TENANCY_HEADER, or run 'tenant:hostname {code} --add=<hostname>'.");
        return new Dictionary<string, string> { [HeaderNames.Host] = shared, [name] = value };
    }

    public async Task<T> RunAsync<T>(string code, Func<IServiceProvider, Task<T>> action, CancellationToken cancellationToken) =>
        await tenancy.RunAsync(await FindAsync(code, cancellationToken).ConfigureAwait(false), action).ConfigureAwait(false);

    private async Task<Tenant> FindAsync(string code, CancellationToken cancellationToken) =>
        await store.FindByCodeAsync(code, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"There is no tenant '{code}'. Run 'tenant:create {code} --hostname=<hostname>' on the database of the test.");
}
