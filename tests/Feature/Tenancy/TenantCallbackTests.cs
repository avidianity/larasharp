using Larasharp.Framework.Logging;
using System.Collections.Concurrent;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Checks the work that a request leaves to the server: its error reports and its response callbacks.</summary>
public sealed class TenantCallbackTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    [Fact]
    public async Task SameErrorOfTwoTenantsIsReportedOnceForEach()
    {
        var reports = new ConcurrentQueue<string>();
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync(Codes);
        var app = await TenancyWebApp.StartAsync(workspace, services => services.AddLogListener((entry, _) =>
        {
            if (entry.EventName == "exception.reported")
                reports.Enqueue(entry.Json);
            return ValueTask.CompletedTask;
        }));
        await using var appLifetime = app.ConfigureAwait(true);

        foreach (var code in Codes)
        {
            Assert.Equal("500", await app.GetAsync(code + ".example.com", "/failure/same"));
            Assert.Equal("500", await app.GetAsync(code + ".example.com", "/failure/same"));
        }

        Assert.Equal(2, reports.Count(static error => error.Contains("/failure/same", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ResponseCallbacksKeepTheTenant()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync(Codes);
        foreach (var code in Codes)
        {
            var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var app = await TenancyWebApp.StartAsync(workspace, services => services.AddSingleton(completed));
            await using var appLifetime = app.ConfigureAwait(true);
            await app.SendAsync("POST", code + ".example.com", "/items/1/item-of-" + code, ("Idempotency-Key", "item"));

            var (_, _, response) = await app.SendAsync("GET", code + ".example.com", "/callbacks");
            Assert.Equal(code, Assert.Single(response.Headers.GetValues("X-Starting")));
            Assert.Equal($"{code}:item-of-{code}", await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), TenancyWorkspace.Token));
        }
    }

    [Fact]
    public async Task ResponseCallbacksKnowTheUserOnlyInTheTenantOfTheRequest()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync(Codes);
        var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = await TenancyWebApp.StartAsync(workspace, services => services.AddSingleton(completed));
        await using var appLifetime = app.ConfigureAwait(true);

        await app.GetAsync("aa.example.com", "/callbacks/actors/bb", (TenancyWebApp.UserHeader, "7"));

        Assert.Equal("central:none,bb:none,aa:7", await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), TenancyWorkspace.Token));
    }
}
