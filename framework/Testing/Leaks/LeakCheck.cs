using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Security.Cryptography;

namespace Larasharp.Framework.Testing.Leaks;

/// <summary>Runs the action in two tenants and collects where data crossed.</summary>
internal sealed class LeakCheck(
    TestClient client, ITenantGateway tenants, LeakStores stores, Func<TestClient, TenantProbe, Task> action, CancellationToken cancellationToken)
{
    public static LeakCheck Create(TestClient client, Func<TestClient, TenantProbe, Task> action, CancellationToken cancellationToken)
    {
        var services = client.Services ?? throw new InvalidOperationException("TenantLeak needs a TestClient that knows the services of the application.");
        var tenants = services.GetService<ITenantGateway>()
            ?? throw new InvalidOperationException("This application has no tenants. Register TenancyServiceProvider to use TenantLeak.");
        return new LeakCheck(client, tenants, LeakStores.Find(services), action, cancellationToken);
    }

    public async Task<IReadOnlyList<LeakFinding>> RunAsync(string first, string second)
    {
        var secondBefore = await SnapshotAsync(second).ConfigureAwait(false);
        var firstRun = await RunAsync(first).ConfigureAwait(false);
        var secondIdle = await SnapshotAsync(second).ConfigureAwait(false);
        var firstBefore = await SnapshotAsync(first).ConfigureAwait(false);
        var secondRun = await RunAsync(second).ConfigureAwait(false);
        var firstIdle = await SnapshotAsync(first).ConfigureAwait(false);
        var secondAfter = await SnapshotAsync(second).ConfigureAwait(false);
        return
        [
            .. secondIdle.ChangedSince(secondBefore).Select(table => Changed(table, first, second)),
            .. firstIdle.ChangedSince(firstBefore).Select(table => Changed(table, second, first)),
            .. secondAfter.Containing(firstRun.Tenant.Marker).Select(table => LeakReport.Marked("database table", table, secondRun.Tenant, firstRun.Tenant)),
            .. LeakReport.Compare(firstRun, secondRun),
        ];
    }

    private async Task<LeakRun> RunAsync(string code)
    {
        var tenant = new TenantProbe(code, $"leak{RandomNumberGenerator.GetHexString(12, lowercase: true)}");
        var scope = await tenants.RunAsync(
            code, static services => Task.FromResult(IsolationKey.Encode(services.GetRequiredService<IIsolationScope>().Current!)), cancellationToken).ConfigureAwait(false);
        var before = stores.Read();
        var responses = new List<(string Request, TestResponse Response)>();
        await action(client.ForTenant(code).Observe((request, response) =>
        {
            lock (responses)
                responses.Add((request, response));
        }), tenant).ConfigureAwait(false);

        if (responses.Count > 0 && responses.TrueForAll(static entry => entry.Response.Status >= 400))
            throw new TestAssertionException($"No request of tenant '{code}' succeeded, so the test proves nothing. {responses[0].Request} answered {responses[0].Response.Status}.");
        return new LeakRun(
            tenant,
            scope,
            [
                .. stores.Read().Zip(before, static (now, earlier) => now.Skip(earlier.Count)).SelectMany(static uses => uses),
                .. responses.Select(entry => new LeakAccess("response", entry.Request, entry.Request, scope, IsWrite: false, TextOf(entry.Response))),
            ]);
    }

    private Task<DatabaseSnapshot> SnapshotAsync(string code) => tenants.RunAsync(
        code, services => DatabaseSnapshot.ReadAsync(services.GetRequiredService<IDatabaseConnection>(), cancellationToken), cancellationToken);

    private static LeakFinding Changed(string table, string worker, string owner) =>
        new(table, $"database table '{table}' of tenant '{owner}' changed while only tenant '{worker}' worked");

    private static string TextOf(TestResponse response) =>
        string.Join('\n', response.Response.Headers.SelectMany(static header => header.Value).Append(response.Body));
}
