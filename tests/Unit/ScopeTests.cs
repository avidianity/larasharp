using Larasharp.Framework.Bootstrap;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit;

public sealed class ScopeTests
{
    [Fact(DisplayName = "LS-002__services")]
    public void NamedServicesStayClosed()
    {
        var names = typeof(NamedServices<,,,,,>).GetProperties().Select(property => property.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Cache", "Clock", "Config", "Event", "Log", "Mail", "Notify", "Queue", "Storage"], names);
    }

    [Fact(DisplayName = "LS-002__scopes")]
    public async Task IsolatesConcurrentScopesAndRevokesCapturedBindings()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        Task? child = null;
        var first = RunAsync("first", async () =>
        {
            child = Task.Run(async () =>
            {
                await release.Task.WaitAsync(token).ConfigureAwait(true);
                Assert.Throws<InvalidOperationException>(Current);
            }, token);
            ready.SetResult();
            await overlap.Task.WaitAsync(token).ConfigureAwait(true);
            Assert.Equal("first", Current());
        });
        await ready.Task.WaitAsync(token);
        await RunAsync("second", async () =>
        {
            overlap.SetResult();
            await first.ConfigureAwait(true);
            Assert.Equal("second", Current());
        });
        release.SetResult();
        await child!.ConfigureAwait(true);
        Assert.Throws<InvalidOperationException>(Current);
    }

    private static string Current() => ServiceScope.Current<string, string, string, string, string, string>().Cache;

    private static async Task RunAsync(string fake, Func<Task> action)
    {
        using var fixture = new Fixture();
        var services = new NamedServices<string, string, string, string, string, string>(
            fixture.Clock, fixture.CreateLog(), fake, fake, fake, fake, fake, fake, fixture.Config);
        await ServiceScope.RunAsync(services, action).ConfigureAwait(true);
    }
}
