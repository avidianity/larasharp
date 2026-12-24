using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Events;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

[AfterCommit]
internal sealed record CommittedBroadcast(string Name) : IShouldBroadcast
{
    public IReadOnlyList<Channel> BroadcastOn() => [new("orders")];
}
