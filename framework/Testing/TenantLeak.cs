using Larasharp.Framework.Testing.Leaks;

namespace Larasharp.Framework.Testing;

/// <summary>Runs an action in one tenant and then in another one, and fails when data of one reaches the other.</summary>
/// <remarks>
/// It compares the two tenant databases before and after, and reads the history of <see cref="CacheFake"/>, <see cref="FilesystemFake"/>,
/// <see cref="QueueFake"/> and <see cref="BroadcastFake"/>, so the application must register these four fakes.
/// </remarks>
public static class TenantLeak
{
    /// <summary>Runs <paramref name="action"/> in both tenants, with a client that sends its requests to the tenant.</summary>
    /// <param name="client">A client of the application, whose headers and identity both tenants use.</param>
    /// <param name="first">The code of the tenant that runs first.</param>
    /// <param name="second">The code of the tenant that runs second.</param>
    /// <param name="action">The work of one tenant.</param>
    /// <param name="allowed">The tables, keys, paths, jobs and channels that both tenants share on purpose, as the failure message names them.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="TestAssertionException">Data crossed. The message names each store, key or table, and both tenants.</exception>
    public static Task AssertNoneAsync(
        TestClient client,
        string first,
        string second,
        Func<TestClient, Task> action,
        IReadOnlyCollection<string>? allowed = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return AssertNoneAsync(client, first, second, (tenant, _) => action(tenant), allowed, cancellationToken);
    }

    /// <summary>Runs <paramref name="action"/> in both tenants, and also looks for the marker that the action stores.</summary>
    /// <inheritdoc cref="AssertNoneAsync(TestClient, string, string, Func{TestClient, Task}, IReadOnlyCollection{string}?, CancellationToken)"/>
    public static async Task AssertNoneAsync(
        TestClient client,
        string first,
        string second,
        Func<TestClient, TenantProbe, Task> action,
        IReadOnlyCollection<string>? allowed = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(first);
        ArgumentException.ThrowIfNullOrWhiteSpace(second);
        ArgumentNullException.ThrowIfNull(action);
        if (string.Equals(first, second, StringComparison.Ordinal))
            throw new ArgumentException("A leak needs two different tenants.", nameof(second));

        var check = LeakCheck.Create(client, action, cancellationToken);
        var findings = await check.RunAsync(first, second).ConfigureAwait(false);
        var leaks = findings.Where(finding => allowed?.Contains(finding.Key, StringComparer.Ordinal) != true).Select(static finding => finding.Message).Distinct().ToArray();
        if (leaks.Length > 0)
            throw new TestAssertionException($"Data crossed between tenant '{first}' and tenant '{second}':{Environment.NewLine}- {string.Join($"{Environment.NewLine}- ", leaks)}");
    }
}
