using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>What a session knows about its server and its own login.</summary>
/// <param name="System">The number that <c>initdb</c> gave to the server. A physical copy of a server has the same one.</param>
/// <param name="StartedAt">When the server started, which tells such a copy from the server itself.</param>
/// <param name="Version">The major version.</param>
/// <param name="IsStandby">True when the server only reads.</param>
/// <param name="IsAdministrator">True when the login is a superuser.</param>
/// <param name="SeesAllRows">True when no row-level security applies to the login.</param>
/// <param name="CanCreateDatabases">True when the login may create a database.</param>
/// <param name="CanCreateLogins">True when the login may create a login.</param>
/// <param name="ProcessId">The server process of the session.</param>
/// <param name="Login">The name of the login.</param>
internal sealed record ServerIdentity(
    string System, string StartedAt, int Version, bool IsStandby, bool IsAdministrator, bool SeesAllRows, bool CanCreateDatabases, bool CanCreateLogins, int ProcessId, string Login)
{
    internal static ServerIdentity Read(DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetInt32(2),
        reader.GetBoolean(3),
        reader.GetBoolean(4),
        reader.GetBoolean(5),
        reader.GetBoolean(6),
        reader.GetBoolean(7),
        reader.GetInt32(8),
        reader.GetString(9));
}
