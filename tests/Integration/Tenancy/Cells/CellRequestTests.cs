using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Sends requests to the web server of a cell, and stops it.</summary>
[Trait("Category", "Integration")]
public sealed class CellRequestTests
{
    /// <summary>A router can be late, so a caller that reaches the wrong cell tries again instead of getting a final answer.</summary>
    [DatabaseFact]
    public Task CellServesItsTenantsAndAsksOthersToTryAgain() => CellApp.RunInCellAsync(async app =>
    {
        var web = await TenancyWebApp.StartAsync(app.Workspace).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);
        Assert.Equal(["serve"], await app.ExecuteAsync("select role from framework.cell_instances").ConfigureAwait(false));
        Assert.Equal("aa:aa", await web.GetAsync("aa.example.com", "/tenant").ConfigureAwait(false));
        await AssertTryAgainAsync(web, "bb.example.com").ConfigureAwait(false);

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await CellApp.BeatAsync(web.Web.Services).ConfigureAwait(false);

        await AssertTryAgainAsync(web, "aa.example.com").ConfigureAwait(false);
    });

    /// <summary>The process ends its requests first. A gate that closes before would cut off work that the server already accepted.</summary>
    [DatabaseFact]
    public Task StoppingServerFinishesItsRequestsBeforeTheGateCloses() => CellApp.RunInCellAsync(async app =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var web = await TenancyWebApp.StartAsync(
            app.Workspace,
            services => services.AddTransient(provider => new StoppingController(started, provider)),
            controllers: [typeof(StoppingController)]).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);

        var request = web.GetAsync("aa.example.com", "/stopping");
        // A refused request never starts the work, and its answer must fail the test at once.
        await Task.WhenAny(started.Task, request).WaitAsync(CellApp.Token).ConfigureAwait(false);
        Assert.True(started.Task.IsCompleted);
        await web.Web.StopAsync(CellApp.Token).ConfigureAwait(false);

        Assert.Equal("Open", await request.ConfigureAwait(false));
        Assert.Empty(await app.ExecuteAsync("select id from framework.cell_instances").ConfigureAwait(false));
    });

    private static async Task AssertTryAgainAsync(TenancyWebApp web, string host)
    {
        var (status, _, response) = await web.SendAsync("GET", host, "/tenant").ConfigureAwait(false);
        using (response)
            Assert.Equal((503, true), (status, response.Headers.RetryAfter is not null));
    }
}
