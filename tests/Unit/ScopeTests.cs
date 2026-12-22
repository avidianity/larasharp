using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit;

public sealed class ScopeTests
{
    [Fact(DisplayName = "LS-002__services")]
    public void NamedServicesStayClosed()
    {
        var names = typeof(ApplicationServices).GetProperties().Select(property => property.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Auth", "Broadcast", "Cache", "Clock", "Config", "Context", "Crypt", "Database", "Event", "Hash", "Log", "Mail", "Notify", "Process", "Queue", "Storage"], names);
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

    private static string Current() => ServiceScope.Services.Clock.Today().Day == 1 ? "first" : "second";

    private static async Task RunAsync(string fake, Func<Task> action)
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 1, fake == "first" ? 1 : 2, 0, 0, 0, TimeSpan.Zero));
        using var services = new ServiceCollection().AddSingleton(clock).BuildServiceProvider();
        await ServiceScope.RunAsync(new ApplicationServices(services), action).ConfigureAwait(true);
    }
}
