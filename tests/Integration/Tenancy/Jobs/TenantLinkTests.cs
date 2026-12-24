using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Makes file links in jobs, where no request names a host.</summary>
[Trait("Category", "Integration")]
public sealed class TenantLinkTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryQueue]
    public Task JobsAndMailLinkToTheHostnameOfTheirTenant(string database, string connection) => TenantQueue.RunAsync(database, connection, async app =>
    {
        foreach (var code in (string[])["aa", "bb"])
            await app.InTenantAsync(code, static queue => queue.DispatchAsync(new LinkJob(), Token)).ConfigureAwait(true);
        await app.Services.GetRequiredService<ITenancy>().RunCentralAsync(static central =>
            central.GetRequiredService<QueueManager>().DispatchAsync(new LinkJob(), Token)).ConfigureAwait(true);

        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in (string[])["aa", "bb"])
        {
            var links = Links(app, code);
            Assert.Equal(2, links.Length);
            Assert.All(links, link => Assert.StartsWith($"https://{code}.example.com/files/~iso/", link.AbsoluteUri, StringComparison.Ordinal));
            await TenancyWorkspace.InTenantAsync(app.Services, code, services => AssertOpensAsync(services, links, "file of " + code)).ConfigureAwait(true);
        }

        Assert.All(Links(app, "central"), static link => Assert.StartsWith("https://localhost/files/", link.AbsoluteUri, StringComparison.Ordinal));
    }, new DeliveryModule());

    private static Uri[] Links(TenantQueue app, string scope) =>
        [.. app.EntriesOf(scope).Select(static entry => entry.Replace("mail ", "", StringComparison.Ordinal))
            .Where(static entry => entry.StartsWith("https:", StringComparison.Ordinal)).Select(static entry => new Uri(entry))];

    private static async Task AssertOpensAsync(IServiceProvider services, Uri[] links, string content)
    {
        foreach (var link in links)
        {
            var stream = await services.GetRequiredService<FilesystemManager>().Disk().OpenUrlAsync(link, Token).ConfigureAwait(true);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream);
            Assert.Equal(content, await reader.ReadToEndAsync(Token).ConfigureAwait(true));
        }
    }
}
