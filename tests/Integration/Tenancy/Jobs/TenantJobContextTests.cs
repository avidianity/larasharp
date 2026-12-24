using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Follows the log context of one tenant through jobs of another tenant and of the central application.</summary>
[Trait("Category", "Integration")]
public sealed class TenantJobContextTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    [InlineData("pgsql", "sync")]
    public Task JobsHaveTheContextOfTheirOwnTenantOnly(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        await app.InTenantAsync("aa", async queue =>
        {
            AddSecrets(app, "aa");
            await queue.DispatchAsync(new ContextJob(), Token).ConfigureAwait(true);
            await app.InTenantAsync("bb", nested => nested.DispatchAsync(new ContextJob(), Token)).ConfigureAwait(true);
            await InCentralAsync(app, central => central.GetRequiredService<QueueManager>().DispatchAsync(new ContextJob(), Token)).ConfigureAwait(true);
            Assert.Equal("customer-of-aa", app.Services.GetRequiredService<IContextRepository>().Get("customer"));
        }).ConfigureAwait(true);
        await app.DrainAsync().ConfigureAwait(true);

        Assert.Equal(["""job {"tenant":"aa","customer":"customer-of-aa"} {"iban":"iban-of-aa"}"""], RecordsOf(app, "aa"));
        Assert.Equal(["""job {"tenant":"bb"} {}"""], RecordsOf(app, "bb"));
        Assert.Equal(["job {} {}"], RecordsOf(app, "central"));
    });

    [DatabaseTheory, EveryQueue]
    public Task CentralContextDoesNotEnterTheJobOfATenant(string database, string connection) => TenantQueue.RunAsync(database, connection, app => InCentralAsync(app, async central =>
    {
        AddSecrets(app, "admin");
        await central.GetRequiredService<QueueManager>().DispatchAsync(new ContextJob(), Token).ConfigureAwait(true);
        await app.InTenantAsync("bb", nested => nested.DispatchAsync(new ContextJob(), Token)).ConfigureAwait(true);
        await app.DrainAsync().ConfigureAwait(true);

        Assert.Equal(["""job {"tenant":"bb"} {}"""], RecordsOf(app, "bb"));
        Assert.Equal(["""job {"customer":"customer-of-admin"} {"iban":"iban-of-admin"}"""], RecordsOf(app, "central"));
    }));

    [DatabaseTheory, EveryDatabase]
    public Task LogLinesHaveTheContextOfTheirOwnTenantOnly(string database) => TenantQueue.RunAsync(database, "sync", async app =>
    {
        await TenancyWorkspace.InTenantAsync(app.Services, "aa", async services =>
        {
            AddSecrets(app, "aa");
            await TenancyWorkspace.InTenantAsync(app.Services, "bb", static nested => ContextJob.RecordAsync(nested, "nested", Token)).ConfigureAwait(true);
            await InCentralAsync(app, static central => ContextJob.RecordAsync(central, "nested", Token)).ConfigureAwait(true);
            await TenancyWorkspace.InTenantAsync(app.Services, "aa", static nested => ContextJob.RecordAsync(nested, "nested", Token)).ConfigureAwait(true);
            await ContextJob.RecordAsync(services, "outer", Token).ConfigureAwait(true);
        }).ConfigureAwait(true);

        const string Own = """{"tenant":"aa","customer":"customer-of-aa"} {"iban":"iban-of-aa"}""";
        Assert.Equal(["nested " + Own, "outer " + Own], RecordsOf(app, "aa"));
        Assert.Equal(["""nested {"tenant":"bb"} {}"""], RecordsOf(app, "bb"));
        Assert.Equal(["nested {} {}"], RecordsOf(app, "central"));
    });

    private static Task InCentralAsync(TenantQueue app, Func<IServiceProvider, Task> action) =>
        app.Services.GetRequiredService<ITenancy>().RunCentralAsync(action);

    private static void AddSecrets(TenantQueue app, string owner) =>
        app.Services.GetRequiredService<IContextRepository>().Add("customer", "customer-of-" + owner).AddHidden("iban", "iban-of-" + owner);

    private static IEnumerable<string> RecordsOf(TenantQueue app, string code) =>
        app.EntriesOf(code).Where(static entry => !entry.StartsWith("processed", StringComparison.Ordinal));
}
