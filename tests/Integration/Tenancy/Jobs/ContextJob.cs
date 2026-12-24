using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Writes the log context of its run to the journal, as a log line has it and with the hidden values.</summary>
internal sealed class ContextJob : Job
{
    public string Name { get; init; } = "job";

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
        RecordAsync(context.Services!, Name, cancellationToken);

    internal static Task RecordAsync(IServiceProvider services, string name, CancellationToken cancellationToken) =>
        services.GetRequiredService<Log>().Build(new JournalLog(services)).WriteAsync(Severity.Info, name, cancellationToken);

    private sealed class JournalLog(IServiceProvider services) : ILogDriver
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            var logged = JsonNode.Parse(entry.Json)!["Context"]?.ToJsonString() ?? "{}";
            var hidden = JsonSerializer.Serialize(services.GetRequiredService<IContextRepository>().AllHidden());
            services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:{entry.EventName} {logged} {hidden}");
            return Task.CompletedTask;
        }
    }
}
