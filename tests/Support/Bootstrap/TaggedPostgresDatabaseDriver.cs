using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Database;
using System.Data.Common;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class TaggedPostgresDatabaseDriver() : DelegatingDatabaseDriver(new PostgresDatabaseDriver())
{
    public override DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) =>
        base.CreateDataSource(
            (PostgresConnectionOptions)options with { ApplicationName = useReadReplica ? "larasharp-read" : "larasharp-write" },
            useReadReplica);
}
