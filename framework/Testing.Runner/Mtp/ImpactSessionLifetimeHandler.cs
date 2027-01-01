using Larasharp.Framework.Testing.Runner.Cli;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.Extensions.TestHost;
using Microsoft.Testing.Platform.Messages;
using Microsoft.Testing.Platform.OutputDevice;
using Microsoft.Testing.Platform.Services;

namespace Larasharp.Framework.Testing.Runner.Mtp;

internal sealed class ImpactSessionLifetimeHandler(
    ICommandLineOptions commandLine,
    IOutputDevice outputDevice,
    IMessageBus? messageBus = null)
    : ITestSessionLifetimeHandler, IOutputDeviceDataProducer, IDataProducer
{
    private static readonly Type[] ProducedTypes = [typeof(SessionFileArtifact)];

    internal ImpactSessionLifetimeHandler(IServiceProvider services)
        : this(services.GetCommandLineOptions(), services.GetOutputDevice(), services.GetMessageBus())
    {
    }

    public string Uid => "Larasharp.Testing.Runner.Session";

    public string Version => typeof(ImpactSessionLifetimeHandler).Assembly.GetName().Version?.ToString() ?? "0.5.4";

    public string DisplayName => "Larasharp Testing Runner Session";

    public string Description => "Manages Test Impact Analysis and sharding session state and summaries.";

    public Type[] DataTypesProduced => ProducedTypes;

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task OnTestSessionStartingAsync(ITestSessionContext testSessionContext)
    {
        var options = RunnerOptions.From(commandLine);
        ImpactSessionContext.SetCurrent(new ImpactSessionContext(options));
        return Task.CompletedTask;
    }

    public async Task OnTestSessionFinishingAsync(ITestSessionContext testSessionContext)
    {
        var context = ImpactSessionContext.Current;
        ImpactSessionContext.SetCurrent(null);
        if (context is null)
            return;

        if (messageBus is not null)
        {
            foreach (var artifactPath in context.SnapshotArtifacts())
            {
                if (!File.Exists(artifactPath))
                    continue;

                var artifact = new SessionFileArtifact(
                    testSessionContext.SessionUid,
                    new FileInfo(artifactPath),
                    "Larasharp timing observations",
                    "Raw per-shard class and collection timing observations.");
                await messageBus.PublishAsync(this, artifact).ConfigureAwait(false);
            }
        }

        var lines = context.SnapshotSummary();
        if (lines.Length == 0)
            return;

        foreach (var line in lines)
            await outputDevice.DisplayAsync(this, new SessionMessageOutputDeviceData(line), testSessionContext.CancellationToken).ConfigureAwait(false);
    }
}
