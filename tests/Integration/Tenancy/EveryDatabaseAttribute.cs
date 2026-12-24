using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Runs a theory once for each database driver.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class EveryDatabaseAttribute() : ClassDataAttribute(typeof(Drivers))
{
    [SuppressMessage("Performance", "CA1812", Justification = "xUnit creates it from its type.")]
    private sealed class Drivers : TheoryData<string>
    {
        public Drivers()
        {
            Add("pgsql");
            Add("sqlite");
        }
    }
}
