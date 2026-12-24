using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Broadcasting;

/// <summary>
/// Runs alone, because a burst of 1,200 members fills the shared thread pool for seconds, and the Redis clients of other tests then time out
/// before a thread reads the reply.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "xUnit requires collection definition classes to be public.")]
public sealed class BroadcastBurstGroup
{
    public const string Name = "RedisBroadcastBurst";
}
