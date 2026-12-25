using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>A process that reported its cell and then cannot start must remove its row, because every later move would wait for it.</summary>
[Trait("Category", "Integration")]
public sealed class CellAbortedStartTests
{
    [DatabaseFact]
    public Task ServerWithoutItsPortLeavesNoRow() => CellApp.RunInCellAsync(async app =>
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Record.ExceptionAsync(async () =>
                Assert.NotEqual(0, (await app.Workspace.TryRunAsync("serve", $"--urls=http://{occupied.LocalEndpoint}").ConfigureAwait(false)).ExitCode)).ConfigureAwait(false);
            Assert.True(error is null or IOException, error?.ToString());
            await AssertNoRowAsync(app).ConfigureAwait(false);
        }
    });

    /// <summary>The cell starts before the other parts of the application, and any of them can fail.</summary>
    [DatabaseTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessWithAFailingPartLeavesNoRow(bool isBoot)
    {
        var part = new FailingPart(isBoot);
        await CellApp.RunInCellAsync(async app =>
        {
            var failures = 0;
            part.Rows = () => app.ExecuteAsync("select role from framework.cell_instances");

            foreach (var command in (string[])["queue:work", "schedule:work", "tenant:list"])
            {
                Assert.NotEqual(0, (await app.Workspace.TryRunAsync(command).WaitAsync(TimeSpan.FromMinutes(1), CellApp.Token).ConfigureAwait(false)).ExitCode);
                Assert.Equal(++failures, part.Failures);
                await AssertNoRowAsync(app).ConfigureAwait(false);
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => TenancyWebApp.StartAsync(app.Workspace)).ConfigureAwait(false);
            await AssertNoRowAsync(app).ConfigureAwait(false);
        }, part).ConfigureAwait(false);
    }

    /// <summary>The host has a time for its end, and work that takes all of it must not cost the row.</summary>
    [DatabaseFact]
    public Task ServerWhoseTimeToStopHasPassedLeavesNoRow() => CellApp.RunInCellAsync(async app =>
    {
        var web = await TenancyWebApp.StartAsync(app.Workspace).ConfigureAwait(false);
        await using (web.ConfigureAwait(false))
        {
            Assert.Single(await app.ExecuteAsync("select role from framework.cell_instances").ConfigureAwait(false));
            await Record.ExceptionAsync(() => web.Web.StopAsync(new CancellationToken(canceled: true))).ConfigureAwait(false);
        }

        await AssertNoRowAsync(app).ConfigureAwait(false);
    });

    private static async Task AssertNoRowAsync(CellApp app) =>
        Assert.Empty(await app.ExecuteAsync("select role, state from framework.cell_instances").ConfigureAwait(false));

    /// <summary>Fails while the application starts, after it checked that the process has its row.</summary>
    private sealed class FailingPart(bool isBoot) : IServiceProviderModule, IHostedService
    {
        internal int Failures { get; private set; }

        internal Func<Task<string[]>>? Rows { get; set; }

        public void Register(IServiceCollection services) => services.AddHostedService(_ => this);

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) => isBoot ? FailAsync() : Task.CompletedTask;

        public Task StartAsync(CancellationToken cancellationToken) => isBoot ? Task.CompletedTask : FailAsync();

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private async Task FailAsync()
        {
            if (Rows is null)
                return;
            Assert.Single(await Rows().ConfigureAwait(false));
            Failures++;
            throw new InvalidOperationException("This part cannot start.");
        }
    }
}
