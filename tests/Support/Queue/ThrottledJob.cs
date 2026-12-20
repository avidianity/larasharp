using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Middleware;

namespace Larasharp.Tests.Support.Queue;

internal sealed class ThrottledJob : Job
{
    protected internal override int? Tries => 0;

    protected internal override IReadOnlyList<IJobMiddleware> Middleware() =>
        [new ThrottlesExceptions("api", 2, TimeSpan.FromMinutes(5))];

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"throttled:{context.Attempts}");
        throw new InvalidOperationException("remote down");
    }
}
