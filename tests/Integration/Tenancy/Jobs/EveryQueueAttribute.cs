using System.Diagnostics.CodeAnalysis;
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
            Add("pgsql", "redis");
            Add("sqlite", "redis");
        }
    }
}
