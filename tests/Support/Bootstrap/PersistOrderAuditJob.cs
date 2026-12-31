using System.Diagnostics;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class PersistOrderAuditJob : Job
{
    public string Reference { get; init; } = string.Empty;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var services = context.Services ?? throw new InvalidOperationException("Job services are required.");
        var executionContext = services.GetRequiredService<IContextRepository>();
        var db = services.GetRequiredService<IDatabaseConnection>();
        var cache = services.GetRequiredService<CacheStore>();

        var tenant = executionContext.Get<string>("tenant") ?? string.Empty;
        var hiddenToken = executionContext.GetHidden<string>("audit_secret") ?? string.Empty;
        var activity = Activity.Current;
        var traceId = activity?.TraceId.ToString() ?? string.Empty;
        var parentSpanId = activity?.ParentSpanId.ToString() ?? string.Empty;

        await db.ExecuteAsync(
            SqlQuery.From($"insert into journey_audits (reference, tenant, hidden_token, trace_id, parent_span_id) values ({Reference}, {tenant}, {hiddenToken}, {traceId}, {parentSpanId})"),
            cancellationToken).ConfigureAwait(false);

        await cache.PutAsync(
            $"audit:{Reference}",
            $"{tenant}|{hiddenToken}|{traceId}",
            TimeSpan.FromMinutes(5),
            cancellationToken).ConfigureAwait(false);
    }
}
