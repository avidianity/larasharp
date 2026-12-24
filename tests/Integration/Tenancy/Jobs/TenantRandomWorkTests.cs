using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Tenancy;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Nests random work of two tenants and the central application, and compares it with a simple model of the rules.</summary>
[Trait("Category", "Integration")]
public sealed class TenantRandomWorkTests
{
    private const string Central = "central";
    private const int Trees = 8;
    private static readonly string[] Scopes = ["aa", "bb", Central];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task NestedWorkKeepsItsScopeItsContextAndItsTransaction(string database, string connection) => TenantQueue.RunAsync(database, connection, CheckTreesAsync, new Credentials());

    private static async Task CheckTreesAsync(TenantQueue app)
    {
        for (var seed = 0; seed < Trees; seed++)
        {
            var tree = new Tree(app, seed);
            await tree.RunAsync(null, Central, depth: 0).ConfigureAwait(true);
            await app.DrainAsync().ConfigureAwait(true);
            tree.Check();
        }

        Assert.Empty(app.EntriesOf("logs differ"));
        foreach (var scope in Scopes)
        {
            var records = app.EntriesOf(scope);
            Assert.All(Scopes.Where(other => other != scope), other =>
                Assert.DoesNotContain(records, record => record.Contains("of-" + other, StringComparison.Ordinal)));
        }
    }

    /// <summary>A transaction of one scope. Its work counts only when every transaction around it in the same scope commits.</summary>
    private sealed record Unit(string Scope, Unit? Outer, bool Commits)
    {
        internal bool Counts(string scope) => (Scope != scope || Commits) && (Outer?.Counts(scope) ?? true);
    }

    private sealed class Credentials : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            new JwtAuthenticationServiceProvider().Register(services);
            BroadcastFake.Register(services);
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A seed repeats the same test.")]
    private sealed class Tree(TenantQueue app, int seed)
    {
        private readonly Random random = new(seed);
        private readonly List<(string Scope, string Name, bool Runs)> expected = [];
        private readonly List<(string? Scope, string Channel, bool IsSent)> broadcasts = [];
        private readonly List<(string Scope, string Value)> tokens = [];

        internal async Task RunAsync(Unit? unit, string scope, int depth)
        {
            for (var step = random.Next(1, 4); step > 0; step--)
            {
                var inner = Scopes[random.Next(Scopes.Length)];
                await InScopeAsync(inner, async services =>
                {
                    if (random.Next(2) == 0)
                        AddContext(services, inner);
                    await StartAsync(services, unit, inner).ConfigureAwait(true);
                    if (depth < 4)
                        await NestAsync(services, unit, inner, depth).ConfigureAwait(true);
                    await StartAsync(services, unit, inner).ConfigureAwait(true);
                }).ConfigureAwait(true);
                Assert.Equal(scope == Central ? null : scope, app.Services.GetRequiredService<ITenancy>().Current?.Code);
            }
        }

        internal void Check()
        {
            var failures = expected
                .Where(job => app.EntriesOf(job.Scope).Count(entry => entry.StartsWith(job.Name + " ", StringComparison.Ordinal)) != (job.Runs ? 1 : 0))
                .Select(static job => $"{job.Scope} {job.Name} runs: {job.Runs}");
            Assert.Empty(failures);

            var sent = ((BroadcastFake)app.Services.GetRequiredService<IBroadcaster>()).Recorded.ToLookup(static record => record.Channels[0], static record => record.IsolationScope);
            Assert.All(broadcasts, broadcast => Assert.Equal(broadcast.IsSent ? [broadcast.Scope] : [], sent[broadcast.Channel]));
        }

        private Task NestAsync(IServiceProvider services, Unit? unit, string scope, int depth)
        {
            if (random.Next(3) == 0)
                return RunAsync(unit, scope, depth + 1);
            var opened = new Unit(scope, unit, random.Next(3) > 0);
            return InTransactionAsync(services, opened, async () =>
            {
                await StartAsync(services, opened, scope).ConfigureAwait(true);
                await RunAsync(opened, scope, depth + 1).ConfigureAwait(true);
                await StartAsync(services, opened, scope).ConfigureAwait(true);
            });
        }

        private async Task StartAsync(IServiceProvider services, Unit? unit, string scope)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"job-{seed}-{expected.Count}");
            expected.Add((scope, name, unit?.Counts(scope) ?? true));
            await services.GetRequiredService<QueueManager>().DispatchAsync(new ContextJob { Name = name }, Token).ConfigureAwait(true);
            await BroadcastAsync(services, name, expected[^1].Runs).ConfigureAwait(true);
            await CheckTokensAsync(services, scope).ConfigureAwait(true);
            if (scope != Central)
                Assert.Equal(scope + ".example.com", services.GetRequiredService<StorageDisk>().TemporaryUrl("a.txt", TimeSpan.FromMinutes(1)).Host);
        }

        /// <summary>Broadcasts at once, and from a job that waits for the transaction.</summary>
        private async Task BroadcastAsync(IServiceProvider services, string name, bool runs)
        {
            var scope = services.GetRequiredService<IIsolationScope>().Current;
            broadcasts.AddRange([(scope, name, true), (scope, name + "-queued", runs)]);
            await services.GetRequiredService<IBroadcaster>().BroadcastAsync([name], "saved", new Dictionary<string, object?>(), cancellationToken: Token).ConfigureAwait(true);
            await services.GetRequiredService<QueueManager>().DispatchAsync(
                BroadcastEventJob.Create([name + "-queued"], "saved", new Dictionary<string, object?>(), socketId: null, connection: null), Token).ConfigureAwait(true);
        }

        /// <summary>Issues a token, and tries one that any scope issued before.</summary>
        private async Task CheckTokensAsync(IServiceProvider services, string scope)
        {
            var guard = (JwtAuthGuard)services.GetRequiredService<IAuthManager>().Guard(JwtAuthGuard.GuardName);
            tokens.Add((scope, (await guard.IssueAsync(new AuthUser("7"), null, Token).ConfigureAwait(true)).AccessToken));
            var (issuer, token) = tokens[random.Next(tokens.Count)];
            var result = await guard.AuthenticateAsync(new AuthRequest(new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }), Token).ConfigureAwait(true);
            Assert.Equal(issuer == scope, result.IsAuthenticated);
        }

        private static void AddContext(IServiceProvider services, string scope) =>
            services.GetRequiredService<IContextRepository>().Add("customer", "customer-of-" + scope).AddHidden("iban", "iban-of-" + scope);

        private Task InScopeAsync(string scope, Func<IServiceProvider, Task> action) =>
            scope == Central
                ? app.Services.GetRequiredService<ITenancy>().RunCentralAsync(action)
                : TenancyWorkspace.InTenantAsync(app.Services, scope, action);

        private static async Task InTransactionAsync(IServiceProvider services, Unit unit, Func<Task> work)
        {
            var connection = unit.Scope == Central
                ? services.GetRequiredService<ICentralDatabase>().Connection
                : services.GetRequiredService<IDatabaseConnection>();
            var transaction = connection.TransactionAsync(async _ =>
            {
                await work().ConfigureAwait(true);
                if (!unit.Commits)
                    throw new TimeoutException();
            }, cancellationToken: Token);
            if (unit.Commits)
                await transaction.ConfigureAwait(true);
            else
                await Assert.ThrowsAsync<TimeoutException>(() => transaction).ConfigureAwait(true);
        }
    }
}
