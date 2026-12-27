using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Tests.Support.Database;

/// <summary>The settings of a connection to a <see cref="FakeDbDataSource"/>.</summary>
internal sealed record FakeConnectionOptions(string Name, bool HasReader = false, string Driver = "fake") : DatabaseConnectionOptions(Name, Driver)
{
    public override bool HasReadReplica => HasReader;
}
