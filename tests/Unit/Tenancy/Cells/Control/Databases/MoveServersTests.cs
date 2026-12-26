using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class MoveServersTests
{
    private static readonly ServerIdentity Server = new("7", "monday", 19, IsStandby: false, IsAdministrator: false, SeesAllRows: false, CanCreateDatabases: true, CanCreateLogins: true, 1, "control");

    [Fact]
    public void AStandbyAndAnOldServerAreRefused()
    {
        var database = Open("east", "control");
        Assert.Null(MoveServers.FindRefusal(database, Server));
        Assert.Null(MoveServers.FindRefusal(database, Server with { Version = 17 }));
        Assert.Contains("runs PostgreSQL 16", MoveServers.FindRefusal(database, Server with { Version = 16 }), StringComparison.Ordinal);
        Assert.Contains("is a standby", MoveServers.FindRefusal(database, Server with { IsStandby = true }), StringComparison.Ordinal);
    }

    /// <summary>Two names can mean one server, and a physical copy of a server has the same identifier.</summary>
    [Fact]
    public void OneServerIsKnownByItsIdentifierAndItsStart()
    {
        var move = new TenantDatabaseMove(Guid.Empty, Open("east", "control"), Open("alias", "control"));
        Assert.True(MoveServers.IsOneServer(move, Server, Server));
        Assert.False(MoveServers.IsOneServer(move, Server, Server with { System = "8" }));
        Assert.Contains(
            "not one server",
            Assert.Throws<TenancyException>(() => MoveServers.IsOneServer(move, Server, Server with { StartedAt = "friday" })).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "the same login for both",
            Assert.Throws<TenancyException>(() => MoveServers.IsOneServer(move with { Target = Open("alias", "other") }, Server, Server)).Message,
            StringComparison.Ordinal);
    }

    private static TenantDatabase Open(string host, string login) =>
        new(new DatabaseConnectionOptions("control", "pgsql", host, 5432, "shop", login, new Secret("")), "cell");
}
