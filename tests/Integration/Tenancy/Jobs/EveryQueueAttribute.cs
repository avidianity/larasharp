using System.Diagnostics.CodeAnalysis;
using Larasharp.Tests.Integration.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Runs a theory once for each database driver with each queue connection that works with it.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class EveryQueueAttribute() : ClassDataAttribute(typeof(Connections))
{
    [SuppressMessage("Performance", "CA1812", Justification = "xUnit creates it from its type.")]
    private sealed class Connections : TheoryData<string, string>
    {
        public Connections()
        {
            Add("pgsql", "database");
            AddRedis("pgsql");
            AddRedis("sqlite");
        }

        private void AddRedis(string driver) => Add(new TheoryDataRow<string, string>(driver, "redis")
        {
            Skip = RedisBroadcastBackplaneTests.HasRedis ? null : "Requires disposable Redis service",
        });
    }
}
