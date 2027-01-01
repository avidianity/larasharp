using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Mtp;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.OutputDevice;
using Microsoft.Testing.Platform.Services;
using Microsoft.Testing.Platform.TestHost;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class ImpactSessionLifetimeTests
{
    [Fact]
    public async Task SessionLifecycleStoresOptionsAndDisplaysSummary()
    {
        var output = new CapturingOutputDevice();
        var handler = new ImpactSessionLifetimeHandler(
            new FakeCommandLineOptions(new Dictionary<string, string[]> { ["tia-explain"] = [] }),
            output);

        Assert.True(await handler.IsEnabledAsync());
        Assert.False(string.IsNullOrWhiteSpace(handler.Uid));
        Assert.False(string.IsNullOrWhiteSpace(handler.Version));
        Assert.False(string.IsNullOrWhiteSpace(handler.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(handler.Description));

        var session = new FakeTestSessionContext();
        await handler.OnTestSessionStartingAsync(session);

        var current = ImpactSessionContext.Current;
        Assert.NotNull(current);
        Assert.True(current.Options.TiaExplain);

        current.AddSummary("Line 1");
        current.AddSummary("Line 2");

        await handler.OnTestSessionFinishingAsync(session);

        Assert.Null(ImpactSessionContext.Current);
        Assert.Equal(["Line 1", "Line 2"], output.Messages);
    }

    [Fact]
    public async Task FinishingWithNoContextOrNoSummaryIsNoOp()
    {
        var output = new CapturingOutputDevice();
        var handler = new ImpactSessionLifetimeHandler(new FakeCommandLineOptions(), output);
        var session = new FakeTestSessionContext();

        ImpactSessionContext.SetCurrent(null);
        await handler.OnTestSessionFinishingAsync(session);
        Assert.Empty(output.Messages);

        await handler.OnTestSessionStartingAsync(session);
        await handler.OnTestSessionFinishingAsync(session);
        Assert.Empty(output.Messages);
    }

    [Fact]
    public void TiaAlwaysRunAttributeCanBeAppliedToClassesAndMethods()
    {
        var usage = (AttributeUsageAttribute)Attribute.GetCustomAttribute(typeof(TiaAlwaysRunAttribute), typeof(AttributeUsageAttribute))!;
        Assert.Equal(AttributeTargets.Class | AttributeTargets.Method, usage.ValidOn);
        Assert.True(usage.Inherited);
        Assert.False(usage.AllowMultiple);
    }

    private sealed class FakeTestSessionContext : ITestSessionContext
    {
        public SessionUid SessionUid => new("test-session");

        public CancellationToken CancellationToken => CancellationToken.None;
    }

    private sealed class CapturingOutputDevice : IOutputDevice
    {
        internal List<string> Messages { get; } = [];

        public Task DisplayAsync(IOutputDeviceDataProducer producer, IOutputDeviceData data, CancellationToken cancellationToken)
        {
            if (data is SessionMessageOutputDeviceData message)
                Messages.Add(message.Message);
            return Task.CompletedTask;
        }
    }
}
